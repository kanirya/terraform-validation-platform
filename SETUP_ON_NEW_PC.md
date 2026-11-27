# Setup on a Different PC

This project contains a .NET backend, a React/Vite frontend, Terraform sample files, and local infrastructure services for PostgreSQL, Redis, and LocalStack.

## What to Install

Install these tools on the new PC before running the project:

- .NET SDK 10.0 or newer preview/stable SDK that supports `net10.0`
- Node.js 20 LTS or newer
- npm, included with Node.js
- Docker Desktop
- Terraform CLI
- Git, optional but recommended

## Files Not Included in the Transfer Archive

The transfer archive intentionally skips generated or machine-specific folders. Recreate them on the new PC with restore/install commands.

- `packages/frontend/node_modules/`
- `packages/frontend/dist/`
- Any `.NET` `bin/` and `obj/` folders
- `.vs/`
- `.git/`
- `.terraform/`
- Terraform state/plan output files such as `*.tfstate`, `*.tfplan`, `tfplan`, and `tfrefresh`
- Log, coverage, and temporary output files

## Unpack the Project

1. Copy the transfer `.zip` file to the new PC.
2. Extract it to a folder such as:

```powershell
C:\Creative Work\TF AWS semulation
```

Any folder is fine, but avoid paths that require administrator permissions.

## Start Local Services

From the project root, start the local dependencies:

```powershell
docker compose up -d
```

This starts:

- PostgreSQL on `localhost:5432`
- Redis on `localhost:6379`
- LocalStack on `localhost:4566`

To stop them later:

```powershell
docker compose down
```

## Restore and Build the Backend

From the project root:

```powershell
dotnet restore TerraformValidation.slnx
dotnet build TerraformValidation.slnx
```

Run the API:

```powershell
dotnet run --project src\TerraformValidation.Api\TerraformValidation.Api.csproj
```

The frontend development proxy expects the API at `http://localhost:5000`. If the API starts on a different port, update `packages/frontend/vite.config.ts` or set the API launch profile accordingly.

## Restore and Run the Frontend

From the frontend folder:

```powershell
cd packages\frontend
npm install
npm run dev
```

Open the Vite URL printed in the terminal, usually:

```text
http://localhost:5173
```

## Folders the Platform May Open

`src/TerraformValidation.Api/appsettings.Development.json` lists the folders the folder browser and
local workspaces may use, under `Platform:Workspace:AllowedRoots`. The checked-in values point at
`C:\Users\KamranAli\...`. On another PC, change them to your own folders, for example:

```json
"Workspace": {
  "AllowedRoots": ["C:\\Creative Work\\TF AWS semulation\\test-terraform", "C:\\Users\\<you>\\source"]
}
```

## Plan-Only, Local Apply and Real Apply

- **Plan-only** runs plan against the AWS account in the workspace's variables. Applying or
  destroying them is refused unless `Platform:FeatureFlags:AllowRealAwsApply` is `true`.
- **Local-apply** runs need LocalStack (`docker compose up -d` starts it) and
  `Platform:FeatureFlags:EnableLocalstack=true`. They plan and apply against LocalStack only.
- TFLint and Checkov are optional. When they are not installed the run report says the scan was
  skipped. Install them (`choco install tflint`, `pip install checkov`) for full static analysis.

## Infrastructure Agent

The agent tab needs an AI model. Set one before starting the API, for example
`$env:Agent__Provider = "anthropic"; $env:Agent__ApiKey = "<key>"`, or run a local model with Ollama and set
`$env:Agent__BaseUrl = "http://localhost:11434/v1"` and `$env:Agent__Model = "qwen3"`. Instead of a server
setting, an organization admin can save the company's key in the app under Settings → Company AI key; the
agent then uses that key for the company's workspaces. Without a model the tab shows how to configure one. See `docs/ai-agent.md` for the tools, safety rules and the AWS watcher.

## Terraform Sample Folder

The sample Terraform files are in:

```text
test-terraform
```

If you need to initialize Terraform there:

```powershell
cd test-terraform
terraform init
terraform validate
```

Generated Terraform state, plan, and cache files should stay local to each PC and should not be transferred unless you specifically need them.

## Useful Verification Commands

Run backend tests:

```powershell
dotnet test TerraformValidation.slnx
```

Run frontend checks:

```powershell
cd packages\frontend
npm test
npm run build
```

## Common Issues

- If Docker services are already using ports `5432`, `6379`, or `4566`, stop the conflicting services or change the ports in `docker-compose.yml`.
- If the frontend cannot reach the API, confirm the API is running and that `packages/frontend/vite.config.ts` points `/api` to the correct backend URL.
- If `dotnet build` says `net10.0` is unsupported, install a newer .NET SDK that supports `net10.0`.
- If `npm install` fails, delete any partially created `node_modules` folder and run `npm install` again from `packages/frontend`.
