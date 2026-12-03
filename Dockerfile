# syntax=docker/dockerfile:1

# ---- build: SDK + Node (UI build) + publish -------------------------------------------------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build

RUN curl -fsSL https://deb.nodesource.com/setup_22.x | bash - \
    && apt-get install -y --no-install-recommends nodejs \
    && rm -rf /var/lib/apt/lists/*

ARG MIDWAY_BUILD=0
ARG MIDWAY_COMMIT=local
ARG MIDWAY_VERSION=
ARG MIDWAY_BASE=0.1.0

WORKDIR /src
COPY . .
RUN dotnet publish src/Midway.Server -c Release -o /app \
    -p:MidwayBuild=$MIDWAY_BUILD -p:MidwayCommit=$MIDWAY_COMMIT -p:MidwayVersion=$MIDWAY_VERSION -p:MidwayBase=$MIDWAY_BASE

# ---- runtime --------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# UI and API on 8080; listeners on whatever ports you give them (9000+ by convention).
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 \
    MIDWAY_DATA=/data
EXPOSE 8080
VOLUME /data
ENTRYPOINT ["dotnet", "Midway.Server.dll"]
