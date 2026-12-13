FROM mcr.microsoft.com/dotnet/sdk:10.0.401@sha256:e70cdb7f80b0348f5cb85f19a8f670fca061f033d57eed12fa003d58b0e06317 AS build
WORKDIR /src

COPY . .
RUN dotnet restore "src/Services/Listings/SmartLost.ListingsService.Api/SmartLost.ListingsService.Api.csproj" --locked-mode
RUN dotnet publish "src/Services/Listings/SmartLost.ListingsService.Api/SmartLost.ListingsService.Api.csproj" --no-restore --configuration Release --output /app/publish /p:UseAppHost=false

FROM build AS migrations-build
RUN dotnet tool restore
RUN dotnet ef migrations bundle --no-build --configuration Release \
    --project src/Services/Listings/SmartLost.ListingsService.Infrastructure \
    --startup-project src/Services/Listings/SmartLost.ListingsService.Infrastructure \
    --context ListingsDbContext --output /app/migrations/efbundle

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime-base
# USN-8996-1: patch inherited APT packages; use HTTPS while updating APT itself.
RUN sed -i 's|http://|https://|g' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade apt libapt-pkg6.0t64 libc-bin libc6 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' apt)" ge 2.8.4ubuntu0.1 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libapt-pkg6.0t64)" ge 2.8.4ubuntu0.1 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc-bin)" ge 2.39-0ubuntu8.13 \
    && dpkg --compare-versions "$(dpkg-query -W -f='${Version}' libc6)" ge 2.39-0ubuntu8.13 \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

FROM runtime-base AS migrations
COPY --from=migrations-build /app/migrations/efbundle .
USER app
ENTRYPOINT ["./efbundle"]

FROM runtime-base AS runtime
COPY --from=build /app/publish .
USER app

ENTRYPOINT ["dotnet", "SmartLost.ListingsService.Api.dll"]
