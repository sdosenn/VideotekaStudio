$ErrorActionPreference = 'Stop'
dotnet run --project (Join-Path $PSScriptRoot 'VideotekaStudio.App/VideotekaStudio.App.csproj') @args
