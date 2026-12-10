using System.Collections.Concurrent;
using System.Globalization;

namespace Nashi.Core;

/// A GPU H.264 encoder the pinned FFmpeg can drive on this PC.
public enum HardwareVideoEncoder { Nvenc, QuickSync }

/// Moves Nashi's constant-quality H.264 encodes to the GPU when one is available. The libx264 arguments stay the
/// reference: the GPU form is derived from them, and MediaEngine reruns them unchanged when the GPU refuses a file.
public static class HardwareVideo
{
    private static readonly ConcurrentDictionary<string,Lazy<Task<HardwareVideoEncoder?>>> probes=new(StringComparer.OrdinalIgnoreCase);

    /// The first encoder that opens a small test frame, NVENC before Quick Sync; null when none does. Each FFmpeg path is
    /// probed once per session: a missing driver or an unsupported GPU fails in well under a second.
    public static Task<HardwareVideoEncoder?> DetectAsync(string ffmpeg)=>probes.GetOrAdd(ffmpeg,path=>new(()=>ProbeAsync(path))).Value;

    /// A MediaEngine encoder source that detects the GPU on first use. Cancelling ends only this caller's wait; the shared probe
    /// still finishes and is cached for the next export.
    public static Func<CancellationToken,Task<HardwareVideoEncoder?>> Detected(string ffmpeg)=>token=>DetectAsync(ffmpeg).WaitAsync(token);
    /// A MediaEngine encoder source that always names this encoder, whether or not this PC has it.
    public static Func<CancellationToken,Task<HardwareVideoEncoder?>> Fixed(HardwareVideoEncoder encoder)=>_=>Task.FromResult<HardwareVideoEncoder?>(encoder);

    private static async Task<HardwareVideoEncoder?> ProbeAsync(string ffmpeg)
    {
        foreach(var encoder in new[]{HardwareVideoEncoder.Nvenc,HardwareVideoEncoder.QuickSync})
        {
            // A stuck driver must not hold up the export that asked; it then runs on libx264 as before.
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await ProcessRunner.RunAsync(ffmpeg,["-hide_banner","-nostdin","-v","error","-f","lavfi","-i","color=size=256x256:rate=30:duration=0.1",..Codec(encoder),..Quality(encoder,23),"-pix_fmt",PixelFormat(encoder),"-f","null","-"],timeout.Token).ConfigureAwait(false);
                return encoder;
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or System.ComponentModel.Win32Exception){}
        }
        return null;
    }

    /// The libx264 encode in these arguments moved to the GPU encoder, or null when they hold no constant-quality libx264
    /// encode (other codecs, stream copies and bitrate targets stay on the CPU). Only the options after "-c:v libx264" are
    /// rewritten, so input paths and filters pass through untouched.
    public static IReadOnlyList<string>? Arguments(IReadOnlyList<string> software,HardwareVideoEncoder encoder)
    {
        var codec=-1;for(var i=0;i+1<software.Count;i++)if(software[i]=="-c:v"&&software[i+1]=="libx264"){codec=i;break;}
        if(codec<0)return null;
        var result=software.Take(codec).ToList();result.AddRange(Codec(encoder));var quality=false;
        for(var i=codec+2;i<software.Count;i++)
        {
            var flag=software[i];var value=i+1<software.Count?software[i+1]:null;
            if(flag is "-b:v" or "-pass" or "-x264-params" or "-x264opts")return null;
            if(flag=="-preset"&&value is not null){i++;continue;}
            if(flag=="-crf"&&double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var crf)){result.AddRange(Quality(encoder,crf));quality=true;i++;continue;}
            if(flag=="-pix_fmt"&&value=="yuv420p"){result.AddRange(["-pix_fmt",PixelFormat(encoder)]);i++;continue;}
            result.Add(flag);
        }
        return quality?result:null;
    }

    /// The GPU quality level for a libx264 CRF, matched on SSIM against libx264 -preset medium on 1080p and 4K clips. NVENC's
    /// constant-quality level runs 5 above the CRF across the slider; Quick Sync's ICQ level runs below it at high quality and
    /// above it at low quality (15 for CRF 16.6, 24 for CRF 23, 33 for CRF 29). Nashi.Verify keeps the table.
    public static int QualityLevel(HardwareVideoEncoder encoder,double crf)=>(int)Math.Clamp(Math.Round(encoder==HardwareVideoEncoder.Nvenc?crf+5:crf*1.45-9,MidpointRounding.AwayFromZero),1,51);

    private static string[] Codec(HardwareVideoEncoder encoder)=>encoder==HardwareVideoEncoder.Nvenc
        ?["-c:v","h264_nvenc","-preset","p4","-tune","hq","-rc","vbr","-b:v","0"]
        :["-c:v","h264_qsv","-preset","medium"];
    private static string[] Quality(HardwareVideoEncoder encoder,double crf)=>[encoder==HardwareVideoEncoder.Nvenc?"-cq":"-global_quality",QualityLevel(encoder,crf).ToString(CultureInfo.InvariantCulture)];
    // Quick Sync takes NV12, the same 4:2:0 8-bit samples as yuv420p in another layout; players see no difference.
    private static string PixelFormat(HardwareVideoEncoder encoder)=>encoder==HardwareVideoEncoder.Nvenc?"yuv420p":"nv12";
}
