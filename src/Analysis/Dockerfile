FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Contracts/Contracts.csproj src/Contracts/
COPY src/Analysis/Analysis.csproj src/Analysis/
RUN dotnet restore src/Analysis/Analysis.csproj
COPY src/Contracts/ src/Contracts/
COPY src/Analysis/ src/Analysis/
RUN dotnet publish src/Analysis/Analysis.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Analysis.dll"]
