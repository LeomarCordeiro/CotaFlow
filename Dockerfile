FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props .
COPY src/ src/

FROM build AS build-api
RUN dotnet publish src/CotaFlow.Api/CotaFlow.Api.csproj -c Release -o /api

FROM build AS build-catalog
COPY tools/CotaFlow.GroupCatalog.Mock/ tools/CotaFlow.GroupCatalog.Mock/
RUN dotnet publish tools/CotaFlow.GroupCatalog.Mock/CotaFlow.GroupCatalog.Mock.csproj -c Release -o /catalog

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM runtime AS catalog
COPY --from=build-catalog /catalog .
ENTRYPOINT ["dotnet", "CotaFlow.GroupCatalog.Mock.dll"]

FROM runtime AS api
COPY --from=build-api /api .
ENTRYPOINT ["dotnet", "CotaFlow.Api.dll"]
