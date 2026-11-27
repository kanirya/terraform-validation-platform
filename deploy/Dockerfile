# Multi-stage build for .NET backend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project files
COPY src/TerraformValidation.Domain/TerraformValidation.Domain.csproj src/TerraformValidation.Domain/
COPY src/TerraformValidation.Application/TerraformValidation.Application.csproj src/TerraformValidation.Application/
COPY src/TerraformValidation.Infrastructure/TerraformValidation.Infrastructure.csproj src/TerraformValidation.Infrastructure/
COPY src/TerraformValidation.Api/TerraformValidation.Api.csproj src/TerraformValidation.Api/
RUN dotnet restore src/TerraformValidation.Api/TerraformValidation.Api.csproj

# Copy source and build
COPY src/ src/
RUN dotnet publish src/TerraformValidation.Api/TerraformValidation.Api.csproj -c Release -o /app --no-restore

# Runtime image with Terraform
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install Terraform with checksum verification
ENV TERRAFORM_VERSION=1.9.0
ENV TERRAFORM_SHA256=ab1544c5609b810e5ea2e26ad8278a0e4cf0d86af0035902a79d2acc6c1e34eb
# git is needed for VCS-backed workspaces; Terraform runs apply/destroy and AI-agent commands.
RUN apt-get update && apt-get install -y --no-install-recommends git ca-certificates && \
    apt-get install -y wget unzip && \
    wget -q https://releases.hashicorp.com/terraform/${TERRAFORM_VERSION}/terraform_${TERRAFORM_VERSION}_linux_amd64.zip && \
    echo "${TERRAFORM_SHA256}  terraform_${TERRAFORM_VERSION}_linux_amd64.zip" | sha256sum -c - && \
    unzip terraform_${TERRAFORM_VERSION}_linux_amd64.zip -d /usr/local/bin/ && \
    rm terraform_${TERRAFORM_VERSION}_linux_amd64.zip && \
    apt-get remove -y wget unzip && apt-get autoremove -y && \
    rm -rf /var/lib/apt/lists/*

# Copy app
COPY --from=build /app .

# Create non-root user and workspace directory
RUN adduser --disabled-password --gecos "" appuser && \
    mkdir -p /data/workspaces && \
    chown -R appuser:appuser /app /data/workspaces

USER appuser

ENV ASPNETCORE_URLS=http://+:5000
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 5000

ENTRYPOINT ["dotnet", "TerraformValidation.Api.dll"]
