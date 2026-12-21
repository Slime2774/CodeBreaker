# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY CodeBreaker.Shared/CodeBreaker.Shared.csproj CodeBreaker.Shared/
COPY CodeBreaker.Sandbox.Worker/CodeBreaker.Sandbox.Worker.csproj CodeBreaker.Sandbox.Worker/
RUN dotnet restore CodeBreaker.Sandbox.Worker/CodeBreaker.Sandbox.Worker.csproj

COPY CodeBreaker.Shared/ CodeBreaker.Shared/
COPY CodeBreaker.Sandbox.Worker/ CodeBreaker.Sandbox.Worker/
RUN dotnet publish CodeBreaker.Sandbox.Worker/CodeBreaker.Sandbox.Worker.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
RUN useradd -m -u 1000 -s /usr/sbin/nologin worker
WORKDIR /app

COPY --from=build /app/publish .
USER 1000:1000

ENTRYPOINT ["dotnet", "CodeBreaker.Sandbox.Worker.dll"]
