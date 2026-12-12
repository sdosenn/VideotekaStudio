using System.Text.Json;
using VideotekaStudio.App.Models;

namespace VideotekaStudio.App.Services;

internal static class QtgmcGpuService
{
    internal static string Script(ExportSettings settings)
    {
        if (!settings.EnableDeinterlace || !settings.EnableQtgmcGpu) return string.Empty;
        if (!File.Exists(ExportToolPaths.QtgmcGpuPlugin))
            throw new FileNotFoundException("QTGMC GPU interpolation requires NNEDI3 Vulkan. Run python3 tools/install-qtgmc-gpu.py or disable GPU interpolation.");
        return $$"""
            if not hasattr(core, "nnedi3vk"):
                core.std.LoadPlugin({{JsonSerializer.Serialize(ExportToolPaths.QtgmcGpuPlugin)}})
            # Replace only QTGMC's NNEDI3 interpolation. Motion analysis and all
            # temporal/source-match stages retain havsfunc's original algorithm.
            _stax_cpu_interpolate = havsfunc.QTGMC_Interpolate
            def _stax_gpu_interpolate(Input, InputType, EdiMode, NNSize, NNeurons, EdiQual, EdiMaxD,
                Fallback=None, ChromaEdi='', TFF=None, nnedi3_args={}, eedi3_args={}, opencl=False, device=None):
                if InputType == 1:
                    return Input
                if EdiMode != 'nnedi3' or ChromaEdi not in ('', 'nnedi3'):
                    return _stax_cpu_interpolate(Input, InputType, EdiMode, NNSize, NNeurons, EdiQual,
                        EdiMaxD, Fallback, ChromaEdi, TFF, nnedi3_args, eedi3_args, opencl, device)
                gray = Input.format.color_family == vs.GRAY
                planes = [0] if gray or ChromaEdi else [0, 1, 2]
                result = core.nnedi3vk.NNEDI3(Input, field=3 if TFF else 2, planes=planes,
                    nsize=NNSize, nns=NNeurons, qual=EdiQual, coopvec=False, device_index={{settings.QtgmcGpuDeviceIndex}},
                    num_streams=2, **nnedi3_args)
                if ChromaEdi == 'nnedi3' and not gray:
                    uv = core.nnedi3vk.NNEDI3(Input, field=3 if TFF else 2, planes=[1, 2],
                        nsize=4, nns=0, qual=1, coopvec=False, device_index={{settings.QtgmcGpuDeviceIndex}}, num_streams=2)
                    return core.std.ShufflePlanes([result, uv], planes=[0, 1, 2], colorfamily=Input.format.color_family)
                return result
            havsfunc.QTGMC_Interpolate = _stax_gpu_interpolate
            """;
    }
}
