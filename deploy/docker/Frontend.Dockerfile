FROM node:24-alpine AS build
WORKDIR /app
RUN npm install --no-audit --no-fund --save-exact @microsoft/signalr@10.0.0

FROM nginx:alpine
COPY --from=build /app/node_modules/@microsoft/signalr/dist/browser/signalr.min.js /opt/signalr/
