# One image holds the API and the migrator, so a deployment can never mix versions of the two.
FROM --platform=$BUILDPLATFORM node:26-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --ignore-scripts
COPY web/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/ src/
COPY reports/ reports/
# Demo images accept the sample licence and sample accounts. Never set this for a customer release.
ARG DEMO=false
# Only for the platform of this image: without a runtime, the libraries for Windows, macOS and others add about 1 GB.
ARG TARGETARCH
RUN RUNTIME=linux-$(echo $TARGETARCH | sed 's/amd64/x64/') \
 && dotnet publish src/Custodia.Api -c Release -o /out/api -r $RUNTIME --self-contained false -p:CustodiaDemo=$DEMO \
 && dotnet publish src/Custodia.Migrator -c Release -o /out/migrator -r $RUNTIME --self-contained false -p:CustodiaDemo=$DEMO

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
COPY --from=web /web/dist/ api/wwwroot/
# Kerberos library: used by the database drivers, which log an error at startup without it.
# tini: Linux does not let process 1 end itself by crashing, so without a parent a crashed server runs forever at full CPU.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 tini && rm -rf /var/lib/apt/lists/*
RUN mkdir -p /data/files /data/reports /data/keys /config && chown -R $APP_UID /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_CONTENTROOT=/app/api \
    Licence__FilePath=/config/licence.json \
    Storage__RootPath=/data/files \
    Reports__RootPath=/data/reports \
    Secrets__KeyPath=/data/keys
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=5s --start-period=20s CMD ["bash","-c","exec 3<>/dev/tcp/127.0.0.1/8080; printf 'GET /health/ready HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3; head -1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["tini", "--", "dotnet"]
CMD ["api/Custodia.Api.dll"]
