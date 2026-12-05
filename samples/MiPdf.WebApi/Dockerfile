# Build from the repository root:
#   docker build -f samples/MiPdf.WebApi/Dockerfile -t mipdflib-webapi .
#   docker run --rm -p 8080:8080 mipdflib-webapi
# The base images are pinned by digest; Dependabot proposes the monthly updates.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/MiPdf/ src/MiPdf/
COPY samples/MiPdf.WebApi/ samples/MiPdf.WebApi/
RUN dotnet publish samples/MiPdf.WebApi/MiPdf.WebApi.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:529e320c926237e4e65460db697c580d8f83c0c573bb340e6846a7e8d46cb8bf
WORKDIR /app
COPY --from=build /app .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "MiPdf.WebApi.dll"]
