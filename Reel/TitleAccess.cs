using Reel.Optical;
using Reel.Playback;

namespace Reel;

// Select the reader while holding the existing drive lease. Opening the
// title twice can leave the Windows file cache out of sync with a session.
internal static class TitleAccess
{
    internal static DiscSource Check(DiscSource source, Action<ProbeStep> progress, CancellationToken token)
    {
        if (!source.IsPhysical || source.Kind != DiscKind.BluRay || !source.HasProtectionIndicators)
            return source;
        progress(ProbeStep.DriveFeatures);
        bool? active = AacsFeature.Current(source.Root);
        token.ThrowIfCancellationRequested();
        bool server = Discs.HasPlaybackServer();
        bool direct = (active == false || server) && DiscInput.Available();
        token.ThrowIfCancellationRequested();
        if (server && !direct)
            throw new InvalidDataException("MakeMKV playback requires the verified Blu-ray title reader. Extract the complete Windows release into a new folder.");
        return source with { DriveAacsCurrent = active, FreshTitle = direct, PlaybackServer = server };
    }
}
