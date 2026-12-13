using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Reel;

internal enum DatabaseChoice { Undecided, Skipped, Manual, Automatic }

// Only manage versioned files in Reel's own directory. An atomic state file
// selects the active copy. The previous generation survives a failed update.
internal sealed class DiscDatabase
{
    private sealed class PreferencesChangedException : Exception { }
    private sealed record Settings(int Notice=1, DatabaseChoice Choice=DatabaseChoice.Undecided,
        DateTimeOffset? Checked=null, DateTimeOffset? Published=null, Guid Current=default,
        Guid Previous=default, long Size=0);

    private readonly string root;
    private readonly HttpMessageHandler? transport;
    private readonly TimeProvider clock;
    private volatile Settings state;
    private volatile string? issue;
    private string Preferences=>Path.Combine(root,"preferences.json");
    private string Snapshot(Guid id)=>Path.Combine(root,$"database-{id:N}.cfg");
    internal string? LastIssue=>issue;
    internal DatabaseChoice Choice=>state.Choice;
    internal void Reload()=>state=Read();
    internal DateTimeOffset? InstalledUtc=>state.Published;
    internal bool HasInstall=>Installed(state)!=null;
    internal string? ActivePath
    {
        get
        {
            // Another player may have disabled the copy since this window opened.
            var current=Read();
            return current.Choice is DatabaseChoice.Manual or DatabaseChoice.Automatic?Installed(current):null;
        }
    }

    internal static DiscDatabase? ForUser()
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local)?null:new DiscDatabase(Path.Combine(local,"Reel","FindVUK"));
    }

    internal DiscDatabase(string directory,HttpMessageHandler? handler=null,TimeProvider? clock=null)
    {
        root=Path.GetFullPath(directory);
        transport=handler;
        this.clock=clock??TimeProvider.System;
        state=Read();
    }

    private void CheckFolder()
    {
        // libaacs 0.12.0 converts UTF-8 filenames into a MAX_PATH wchar_t buffer.
        string filename=Snapshot(Guid.Empty);
        if(filename.Length>=260 || !Path.IsPathFullyQualified(filename) ||
            new UTF8Encoding(false,true).GetByteCount(filename)==0 ||
            new DriveInfo(Path.GetPathRoot(root)!).DriveType!=DriveType.Fixed)throw new IOException();
        for(var dir=new DirectoryInfo(root);dir!=null;dir=dir.Parent)
            if(dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
    }

    private string? Installed(Settings data)
    {
        if(data.Current==Guid.Empty || data.Size<=0 || data.Published==null)return null;
        try
        {
            CheckFolder();
            var info=new FileInfo(Snapshot(data.Current));
            return info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                info.Length==data.Size?info.FullName:null;
        }
        catch(Exception){return null;}
    }

    private Settings Read()
    {
        try
        {
            CheckFolder();
            var info=new FileInfo(Preferences);
            if(!info.Exists)return new();
            if(info.Length>4096 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException();
            var saved=JsonSerializer.Deserialize<Settings>(File.ReadAllText(Preferences));
            if(saved is { Notice:1 } && Enum.IsDefined(saved.Choice))return saved;
        }
        catch(Exception){ }
        return new();
    }

    private FileStream Lock()
    {
        CheckFolder();
        Directory.CreateDirectory(root);
        CheckFolder();
        string path=Path.Combine(root,"state.lock");
        if(File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }

    private void Save(Settings next)
    {
        string temp=Path.Combine(root,$"state-{Guid.NewGuid():N}.tmp");
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                JsonSerializer.Serialize(file,next);
                file.Flush(true);
            }
            File.Move(temp,Preferences,true);
            state=next;
        }
        finally{Discard(temp);}
    }

    private static void Discard(string file)
    {
        try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    internal void Disable()
    {
        using var guard=Lock();
        Save(Read() with { Choice=DatabaseChoice.Skipped });
        issue=null;
    }

    internal void SetAutomatic(bool enabled)
    {
        using var guard=Lock();
        var current=Read();
        if(current.Choice is not (DatabaseChoice.Manual or DatabaseChoice.Automatic))
            throw new InvalidOperationException("Enable the database first.");
        Save(current with { Choice=enabled?DatabaseChoice.Automatic:DatabaseChoice.Manual });
    }

    // Only a visible, checked acknowledgement can enroll a profile. Check now
    // and startup checks must respect choices made in another player window.
    internal Task RefreshAsync(bool automatic,IProgress<string>? progress,CancellationToken token,bool acknowledged=false)=>
        Task.Run(()=>Update(automatic,progress,false,token,acknowledged),token);

    internal async Task CheckOnStartupAsync(CancellationToken token)
    {
        if(Choice!=DatabaseChoice.Automatic)return;
        try{await Task.Run(()=>Update(true,null,true,token),token);}
        catch(Exception){ /* Updates must never block playback or raise popups. */ }
    }

    private async Task Update(bool automatic,IProgress<string>? progress,bool background,CancellationToken token,bool acknowledged=false)
    {
        Guid nextId=Guid.NewGuid();
        string stage=Snapshot(nextId);
        bool published=false;
        try
        {
            token.ThrowIfCancellationRequested();
            Settings basis;
            using(var guard=Lock())
            {
                var old=Read();
                state=old;
                basis=old;
                if(background)
                {
                    if(old.Choice!=DatabaseChoice.Automatic)return;
                    if(old.Checked is {} last && clock.GetUtcNow()-last is { TotalHours: >=0 and <24 })return;
                    // Reserve today's check before going online. A server outage
                    // or concurrent launch must not cause a burst of retries.
                    basis=old with {Checked=clock.GetUtcNow()};
                    Save(basis);
                }
                else if(old.Choice is DatabaseChoice.Manual or DatabaseChoice.Automatic)
                {
                    // The checkbox saves changes directly. A stale Check now must
                    // never write its old checkbox value back to preferences.
                    automatic=old.Choice==DatabaseChoice.Automatic;
                }
                else if(!acknowledged)
                    throw new PreferencesChangedException();
                else if(old.Choice==DatabaseChoice.Undecided)
                {
                    // Remember a first acknowledgment without scheduling retries.
                    // Previously disabled copies stay inactive until a successful commit.
                    basis=old with {Choice=DatabaseChoice.Manual};
                    Save(basis);
                }
            }
            var previous=Installed(basis)==null?null:basis.Published;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            var version=await DatabaseDownload.FetchAsync(transport,stage,previous,progress,timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            using var commit=Lock();
            var current=Read();
            if(current!=basis){state=current;throw new PreferencesChangedException();}
            var next=basis with { Checked=clock.GetUtcNow(),
                Choice=automatic?DatabaseChoice.Automatic:DatabaseChoice.Manual };
            if(version!=null)
            {
                next=next with {Published=version,Current=nextId,Previous=basis.Current,Size=new FileInfo(stage).Length};
                Save(next);
                published=true;
                if(basis.Previous!=Guid.Empty && basis.Previous!=basis.Current)Discard(Snapshot(basis.Previous));
            }
            else
            {
                if(Installed(next)==null)throw new InvalidDataException();
                Save(next);
            }
            issue=null;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception ex)
        {
            issue=ex switch {
                PreferencesChangedException=>"Disc database preferences changed. Review your settings and try again.",
                InvalidDataException=>"The FindVUK download failed validation. Reel kept your existing setup.",
                HttpRequestException or OperationCanceledException=>"Reel couldn’t reach FindVUK. Check the connection and try again.",
                _=>"Reel couldn’t save the database. Check local storage or close other Reel setup windows."
            };
            throw new IOException(issue);
        }
        finally{if(!published && File.Exists(stage))Discard(stage);}
    }
}
