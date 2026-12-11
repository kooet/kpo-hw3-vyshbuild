FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Contracts/Contracts.csproj src/Contracts/
COPY src/Store/Store.csproj src/Store/
RUN dotnet restore src/Store/Store.csproj
COPY src/Contracts/ src/Contracts/
COPY src/Store/ src/Store/
RUN dotnet publish src/Store/Store.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Store.dll"]
