FROM golang:1.27.5-alpine@sha256:116c17d8c68fa18fe4d06e6701246279c4640780f2b45d91282fa33b3bc8e3b1 AS build
WORKDIR /src
COPY auth-gateway/go.mod auth-gateway/go.sum ./
RUN go mod download
COPY auth-gateway/*.go ./
RUN CGO_ENABLED=0 GOOS=linux go build -trimpath -ldflags="-s -w" -o /out/auth-gateway .

FROM scratch
COPY --from=build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/ca-certificates.crt
COPY --from=build /out/auth-gateway /auth-gateway
COPY LICENSE THIRD-PARTY-NOTICES.md /licenses/
LABEL org.opencontainers.image.source="https://github.com/helgaarm/FhirGravidAPI" \
      org.opencontainers.image.licenses="MIT AND Apache-2.0 AND BSD-2-Clause AND BSD-3-Clause"
EXPOSE 8080
USER 65532:65532
ENTRYPOINT ["/auth-gateway"]
