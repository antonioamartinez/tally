# Deploying tally to Azure

This folder is a Terraform configuration that runs tally on Azure Container Apps with PostgreSQL Flexible Server and Application Insights. It needs Terraform 1.10 or later, or OpenTofu 1.10 or later. Nothing here has a pipeline that applies it; you run it from your own machine against your own subscription, and it costs money while it exists.

## What it creates

- A resource group holding everything below. Azure also creates a separate `ME_` resource group for the Container Apps environment's own infrastructure and removes it with the environment.
- A virtual network with two subnets: one for the Container Apps environment and one delegated to PostgreSQL. The database has no public endpoint and resolves through a private DNS zone linked to the network.
- PostgreSQL 18 Flexible Server (Burstable B1ms by default) with a `tally` database. The app connects with `SSL Mode=VerifyFull`.
- A Basic container registry, and a user-assigned managed identity with `AcrPull` on it. The app pulls its image with that identity, so the registry has no admin password.
- A Container Apps environment on the Consumption workload profile, sending container logs to a Log Analytics workspace.
- One container app with external HTTPS ingress, running two containers:
  - `tally`, the API and Razor Pages UI on port 8080, configured for Postgres, with migrations at startup and OTLP export turned on. Its startup and readiness probes use `/health`; its liveness probe only checks that port 8080 accepts connections.
  - `otel-collector`, the OpenTelemetry Collector contrib image as a sidecar. It receives OTLP on `localhost:4317`, converts the SDK's cumulative metrics to deltas, and forwards traces, metrics and logs to a workspace-based Application Insights resource. Its config is [`otel-collector.yaml`](otel-collector.yaml).
- Random values for the database password and the JWT signing key, stored as Container Apps secrets.

Azure's own [Container Apps OpenTelemetry agent](https://learn.microsoft.com/azure/container-apps/opentelemetry-agents) would remove the sidecar, but when this was written it was in preview, couldn't send metrics to Application Insights and was configured through the AzAPI provider rather than azurerm, so the sidecar is the plainer choice for now.

## Deploying

You need an Azure subscription you can create resources and role assignments in, the Azure CLI signed in with `az login`, and Terraform 1.10 or later. Step 2 uses ACR Tasks to build in Azure; where a subscription doesn't allow those, build and push from your machine instead with `az acr login --name <registry>`, then `docker build` and `docker push` to `<registry>.azurecr.io/tally:v1`.

```bash
cd infra/azure
cp terraform.tfvars.example terraform.tfvars   # set subscription_id; the file is ignored by git
terraform init

# 1. The registry and the identity that pulls from it. The app can't start until its image
#    exists, so these come first.
terraform apply -target=azurerm_role_assignment.app_acr_pull

# 2. Build the image inside the registry. No local Docker is needed.
az acr build --registry "$(terraform output -raw registry_name)" --image tally:v1 ../..

# 3. Everything else.
terraform apply -var image_tag=v1
terraform output app_url
```

The Razor Pages UI is at the app URL and the API under `/api`. To ship a new build, push a new tag and apply again with that `image_tag`; the app runs in single revision mode, so the new revision replaces the old one.

There are no users on a fresh database. Self-registration creates employees only, so to try the approval flow, set `seed_demo_data = true` for a throwaway environment; the demo password is public in this repository. `enable_api_docs = true` turns on `/scalar`.

`terraform destroy` removes everything it created, including the database. Azure keeps a deleted Flexible Server restorable for a few days, and the provider is set to delete the resource group even though Application Insights adds an alert rule to it that Terraform doesn't manage.

## Rolling back a bad deploy

A deploy here is `terraform apply -var image_tag=<tag>`, so a rollback is the same command with the last tag that worked:

```bash
terraform apply -var image_tag=v1
```

Pushed tags stay in the registry, so the old image is still there. The app runs in single revision mode, so the new revision with the old image replaces the bad one. Keep a note of which tag is live before each deploy; Terraform state holds only the current one.

The database doesn't roll back with the image. Migrations run at startup and only go forward, so the old build starts against the newer schema. That works when the migration only added things (a table, a nullable column), which is how the existing ones are written. If a migration dropped or renamed something the old build reads, rolling back the image isn't enough: restore the server to a point before the deploy with Flexible Server's point-in-time restore (the portal or `az postgres flexible-server restore`), which keeps 7 days of backups here (`backup_retention_days` in `database.tf`). A restore creates a new server, so pointing the app at it means updating the connection string by hand; this configuration doesn't script that, and it hasn't been rehearsed against a live deployment. Anything written after the restore point is lost, so write migrations that only add, and remove old columns in a later release once nothing reads them.

## What costs money

The PostgreSQL server bills for every hour it exists, whether or not anyone uses the app, and is the main fixed cost. The Basic registry has a daily charge. Log Analytics and Application Insights bill by data ingested. The container app scales to zero by default (`min_replicas = 0`) and Container Apps includes a monthly free allowance of compute, so an idle demo costs little there, at the price of a slow first request. Check the Azure pricing calculator for your region before applying.

## Known gaps

- **The React client isn't deployed.** Its nginx config forwards the browser's `Host` header to the API, and Container Apps ingress routes by `Host`, so the proxy would need changing first. The Razor Pages UI and the API are both served by the deployed app.
- **HTTPS detection needs #10.** Container Apps ends TLS and forwards plain HTTP with `X-Forwarded-Proto`. This setup sets `ReverseProxy:KnownNetworks` so the app believes the ingress, but only the app change in #10 reads that setting and `X-Forwarded-Proto`. Until #10 is merged the sign-in cookie goes out without the `Secure` flag, HSTS isn't sent, and the sign-in rate limit counts per ingress proxy instead of per client. Pages are still only served over HTTPS, because the ingress redirects plain HTTP.
- **Forwarded headers are trusted from any address.** With #10 the app takes the client address from the last `X-Forwarded-For` entry. Forwarded headers are trusted from any address because the ingress has none fixed. That relies on the ingress being the only way in, on it adding the browser's address last, and on it setting `X-Forwarded-Proto` itself rather than passing on the browser's. None of these has been checked against a live deployment. Once it is, trusting only the range the ingress connects from would be safer.
- **The app connects as the server's admin login.** A dedicated role with rights on the `tally` database only is the next step. Creating it needs a connection to the private server, which Terraform running outside the network doesn't have.
- **Migrations run at startup.** EF Core takes a lock while migrating, so replicas starting together don't race, but a migration bundle run as a deploy step, as the main README describes, is the cleaner production setup.
- **State holds secrets.** The database password, the signing key and the connection strings are in the state file. Keep state in a remote backend with access control, for example:

  ```hcl
  terraform {
    backend "azurerm" {
      resource_group_name  = "rg-tfstate"
      storage_account_name = "<globally unique name>"
      container_name       = "tfstate"
      key                  = "tally.tfstate"
      use_azuread_auth     = true
    }
  }
  ```

- **Some versions aren't watched by Dependabot.** It raises the azurerm and random version constraints when a new major version comes out; newer releases inside the constraints are picked up by `terraform init`. The collector image tag in `app.tf` and CI, the TFLint ruleset version in `.tflint.hcl` and the Terraform and TFLint versions in CI are bumped by hand.
- **The provider lock file isn't committed.** The first `terraform init` writes `.terraform.lock.hcl`; committing it pins the exact provider builds.

## Checks

CI runs `terraform fmt -check`, `terraform init -backend=false`, `terraform validate` and TFLint with the AzureRM ruleset on this folder, and checks `otel-collector.yaml` with the collector image's own `validate` command. The ruleset's check for `prevent_destroy` on the database is turned off in `.tflint.hcl`, because this environment is meant to be destroyed when you're done with it. None of them need Azure credentials, and none of them create anything. They catch syntax, schema and invalid-value errors, not problems that only Azure reports at apply time.
