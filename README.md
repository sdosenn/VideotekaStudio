# Videoteka Studio

Video editor for post processing of archived taped footage.
For Windows and Linux.

## Features

Built to leverage GPU acceleration whenever possible and to complement current
standard post processing features such as QTGMC deinterlace, Spline36 upscale, video and audio denoise, etc.

## Running the application

```bash
./run.sh          # Linux
```

```powershell
.\run.ps1         # Windows
```

On Windows the app registers its venv's Python with VapourSynth (`%APPDATA%\vapoursynth\vapoursynth.toml`) on start when the entry is missing, so `vspipe` works however the app is launched.

Build without launching:

```bash
dotnet build VideotekaStudio.slnx
```

Run the timeline navigation and edit-history regression checks:

```bash
dotnet run --project VideotekaStudio.Tests
```

Run the complete software line TBC recording check with a synthetic jittered interlaced video and test audio:

```bash
dotnet run --project VideotekaStudio.Tests -- --line-tbc-integration
```
