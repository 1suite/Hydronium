# syntax=docker/dockerfile:1

# Builds the DocFX documentation site and serves it on port 8080.
#
# The build context is the repository root, because the API reference is
# generated from the C# projects that live there:
#
#   docker build -f docs/Dockerfile -t hydronium-docs .
#   docker run --rm -p 8080:8080 hydronium-docs
#   open http://localhost:8080

# Stage 1: generate the static site with DocFX (this also builds the C#
# projects for the API reference, so NuGet restore runs here).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
ENV PATH="/root/.dotnet/tools:${PATH}"
RUN dotnet tool install --global docfx \
 && docfx docs/docfx.json

# Stage 2: serve the generated site with nginx on port 8080.
FROM nginx:alpine
COPY --from=build /src/docs/_site/ /usr/share/nginx/html/
COPY docs/docker/nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 8080
