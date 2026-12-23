FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY CodeBreaker.Shared/ CodeBreaker.Shared/
COPY CodeBreaker.Sandbox/ CodeBreaker.Sandbox/
COPY CodeBreaker.Sandbox.Worker/ CodeBreaker.Sandbox.Worker/
COPY CodeBreaker.Server/ CodeBreaker.Server/
RUN dotnet publish CodeBreaker.Server -c Release -o /publish

FROM docker:28-cli AS cli
FROM mcr.microsoft.com/dotnet/aspnet:10.0
COPY --from=cli /usr/local/bin/docker /usr/local/bin/docker
WORKDIR /app
COPY --from=build /publish/ ./
RUN mkdir -p /data && chown app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
ENTRYPOINT ["dotnet", "CodeBreaker.Server.dll"]
