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
WORKDIR /app

COPY --from=build /app/publish .
RUN chmod -R a+rX /app

ENV DOTNET_EnableDiagnostics=0 \
    DOTNET_gcServer=0 \
    HOME=/tmp

USER 1000:1000

ENTRYPOINT ["dotnet", "CodeBreaker.Sandbox.Worker.dll"]
