# Build from the repository root:
#   docker build -f samples/MiPdf.WebApi/Dockerfile -t mipdflib-webapi .
#   docker run --rm -p 8080:8080 mipdflib-webapi
# The base images are pinned by digest; Dependabot proposes the monthly updates.
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/MiPdf/ src/MiPdf/
COPY samples/MiPdf.WebApi/ samples/MiPdf.WebApi/
RUN dotnet publish samples/MiPdf.WebApi/MiPdf.WebApi.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5
WORKDIR /app
COPY --from=build /app .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "MiPdf.WebApi.dll"]
