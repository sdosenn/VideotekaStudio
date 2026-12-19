# Videoteka Studio

Video editor for post processing of archived taped footage.
For Windows and Linux.

<img width="1802" height="1162" alt="videotekastudio" src="https://github.com/user-attachments/assets/54ac42fc-7783-43a9-86ab-8c00dd94aec6" />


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
