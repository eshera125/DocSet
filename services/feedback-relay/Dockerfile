FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY DocSet.FeedbackRelay.csproj ./
RUN dotnet restore
COPY Program.cs ./
RUN dotnet publish -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
ENV BIND_URL=http://0.0.0.0:8095
ENV STORAGE_DIR=/data
EXPOSE 8095
ENTRYPOINT ["dotnet", "DocSet.FeedbackRelay.dll"]
