# Ashkarrow backend - production image
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Ashkarrow.Api/Ashkarrow.Api.csproj src/Ashkarrow.Api/
RUN dotnet restore src/Ashkarrow.Api/Ashkarrow.Api.csproj
COPY src/ src/
RUN dotnet publish src/Ashkarrow.Api/Ashkarrow.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Database__Provider=Postgres
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Ashkarrow.Api.dll"]
