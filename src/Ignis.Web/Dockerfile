FROM --platform=$BUILDPLATFORM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS dev-deps
WORKDIR /app
COPY package.json package-lock.json /app/
RUN npm ci

FROM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS prod-deps
WORKDIR /app
COPY package.json package-lock.json /app/
RUN npm ci --omit=dev

FROM --platform=$BUILDPLATFORM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS build
WORKDIR /app
COPY --from=dev-deps /app/node_modules /app/node_modules
COPY . /app/
# Docs and FHIR types are generated on the host before docker build (no dotnet here)
RUN mkdir -p /app/.lectio && npx react-router build

FROM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f
COPY --chown=node:node ./package.json package-lock.json /app/
COPY --chown=node:node --from=prod-deps /app/node_modules /app/node_modules
COPY --chown=node:node --from=build /app/build /app/build
COPY --chown=node:node ./server.ts ./origin.server.ts /app/
COPY --chown=node:node --from=build /app/.lectio /app/.lectio
WORKDIR /app
ENV NODE_ENV=production
USER node
EXPOSE 3000
HEALTHCHECK --interval=30s --timeout=3s --start-period=10s --retries=3 \
  CMD wget -qO- http://127.0.0.1:3000/healthz >/dev/null || exit 1
CMD ["npm", "run", "start"]
