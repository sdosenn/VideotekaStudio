#!/usr/bin/env bash
set -euo pipefail

project_dir="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec dotnet run --project "$project_dir/VideotekaStudio.App/VideotekaStudio.App.csproj"
