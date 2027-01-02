FROM golang:1.27.4-bookworm AS build
WORKDIR /src
COPY main.go .
RUN go mod init pubjet \
 && go get github.com/coder/websocket@v1.8.15 \
 && CGO_ENABLED=0 go build -o /out/pubjet .

FROM gcr.io/distroless/static-debian12:nonroot
COPY --from=build /out/pubjet /pubjet
ENTRYPOINT ["/pubjet"]
