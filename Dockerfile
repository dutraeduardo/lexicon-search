FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY global.json LexiconSearch.sln ./
COPY src/Lexicon.Core/Lexicon.Core.csproj src/Lexicon.Core/
COPY src/Lexicon.Application/Lexicon.Application.csproj src/Lexicon.Application/
COPY src/Lexicon.Infrastructure/Lexicon.Infrastructure.csproj src/Lexicon.Infrastructure/
COPY src/Lexicon.Api/Lexicon.Api.csproj src/Lexicon.Api/
RUN dotnet restore src/Lexicon.Api/Lexicon.Api.csproj

COPY src/Lexicon.Core/ src/Lexicon.Core/
COPY src/Lexicon.Application/ src/Lexicon.Application/
COPY src/Lexicon.Infrastructure/ src/Lexicon.Infrastructure/
COPY src/Lexicon.Api/ src/Lexicon.Api/
RUN dotnet publish src/Lexicon.Api/Lexicon.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app

RUN useradd --create-home --shell /usr/sbin/nologin lexicon
USER lexicon

COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "Lexicon.Api.dll"]
