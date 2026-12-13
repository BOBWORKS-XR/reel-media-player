using System.Globalization;

namespace Reel;

internal static class StartPosition
{
    internal const string Usage="Use --start-at=HH:MM:SS with one media file, DVD or Blu-ray. Optional player volume is --volume=0 to --volume=100.";

    internal static bool TryParse(string[] args,out string[] inputs,out int seconds,out int? volume)
    {
        const string prefix="--start-at=";
        const string gain="--volume=";
        static bool IsOption(string arg)=>arg.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
        inputs=args;
        seconds=0;
        volume=null;
        int level=Array.FindIndex(args,arg=>arg.StartsWith(gain,StringComparison.OrdinalIgnoreCase));
        if(level>=0)
        {
            if(!int.TryParse(args[level].AsSpan(gain.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                || value>100)return false;
            volume=value;
            inputs=args=[..args[..level],..args[(level+1)..]];
            if(args.Any(arg=>arg.StartsWith(gain,StringComparison.OrdinalIgnoreCase)))return false;
        }
        int at=Array.FindIndex(args,IsOption);
        if(at<0)return true;
        if(args.Length!=2 || IsOption(args[1-at]) || string.IsNullOrWhiteSpace(args[1-at]) ||
            !TimeSpan.TryParseExact(args[at].AsSpan(prefix.Length),@"hh\:mm\:ss",CultureInfo.InvariantCulture,out var time))
            return false;
        inputs=[args[1-at]];
        seconds=(int)time.TotalSeconds;
        return true;
    }
}
