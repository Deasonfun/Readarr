FROM blampe/rreading-glasses@sha256:e16bedb8e0e6b1a2b2dd67e80b4380f2c4d2db57a2914fe449132df7e8af6245 AS compatibility
FROM golang:1.26-alpine@sha256:a2012b4a1d1f9f7e9f44e0d39b805a901e856b1dd80b4e6ee4338db547050308 AS build
RUN apk add --no-cache git ca-certificates python3
WORKDIR /src
ARG UPSTREAM_REV=a2939b625d91389d3f0a3e58cbc3bfa7ebb8390a
RUN git init . && git remote add origin https://github.com/blampe/rreading-glasses.git && git fetch --depth=1 origin ${UPSTREAM_REV} && git checkout --detach FETCH_HEAD
COPY patches/rreading-glasses-author-accumulation.patch /tmp/author-accumulation.patch
RUN git apply --check /tmp/author-accumulation.patch && git apply /tmp/author-accumulation.patch
COPY --from=compatibility /main /compatibility-main
COPY sync-public-api-token.py /sync-public-api-token.py
RUN python3 /sync-public-api-token.py /compatibility-main /src/internal/gr.go
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build go test ./internal -run '^(TestIncrementalDenormalization|TestDenormalizeMissing|TestSubtitles|TestMergedEditions|TestMergedWorks|TestDenormalizeWorksAccumulatesBatchesDuringRefresh|TestGetWorkCacheHitDoesNotRepairAuthorEdge|TestFuzz)$' -count=1 -timeout=60s
RUN --mount=type=cache,target=/go/pkg/mod --mount=type=cache,target=/root/.cache/go-build CGO_ENABLED=0 go build -buildvcs=false -trimpath -ldflags='-w -s' -o /main ./cmd/rggr
FROM gcr.io/distroless/static:nonroot@sha256:25ac8f0c3b2334a9eb05452266bd4697864a8c8ef0ef71e5e6480d7f92868329
COPY --from=build /main /main
COPY --from=build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/ca-certificates.crt
LABEL org.opencontainers.image.source="https://github.com/blampe/rreading-glasses" org.opencontainers.image.revision="a2939b625d91389d3f0a3e58cbc3bfa7ebb8390a" info.readarr.metadata.patch="author-accumulation-v1"
EXPOSE 8788
ENTRYPOINT ["/main", "serve"]
