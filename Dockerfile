# Multi-stage Dockerfile for deploying Dayro Pulse (.NET 10 LTS) on Render
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy full solution and source so .NET 10 static web assets (blazor.web.js) are always included
COPY DayroPulse.slnx ./
COPY src/ src/

RUN dotnet restore src/DayroPulse.Web/DayroPulse.Web.csproj
RUN dotnet publish src/DayroPulse.Web/DayroPulse.Web.csproj -c Release -o /app/publish /p:UseAppHost=false

# Build-time safeguard: verify Blazor runtime script exists
RUN test -f /app/publish/wwwroot/_framework/blazor.web.js

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:10000
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 10000

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "DayroPulse.Web.dll"]
