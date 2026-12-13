# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Journal.Api.csproj .
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet restore
COPY . .
# No --no-restore: if the package cache was cleared (docker builder prune) while the
# restore layer above stayed cached, publish fetches the missing packages itself.
RUN --mount=type=cache,target=/root/.nuget/packages \
    dotnet publish -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
# Runs as the image's unprivileged "app" user; only data/keys is writable.
RUN mkdir -p /app/data/keys && chown -R app:app /app/data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DataProtection__KeysPath=/app/data/keys
EXPOSE 8080
ENTRYPOINT ["dotnet", "Journal.Api.dll"]
