# syntax=docker/dockerfile:1

FROM node:22-alpine AS build
WORKDIR /app

# Install from the lockfile first so the dependency layer is cached until it changes.
COPY package.json package-lock.json ./
RUN npm ci

COPY . .
RUN npm run build

# Static files behind nginx, which also proxies /api so the browser sees a single origin.
FROM nginxinc/nginx-unprivileged:1.27-alpine AS runtime
COPY nginx/default.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html

# Where the Tally API answers, as seen from this container.
ENV TALLY_API_URL=http://web:8080
EXPOSE 8080
