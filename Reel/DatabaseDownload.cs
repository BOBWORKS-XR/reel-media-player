using System.IO.Compression;
using System.Net;
using System.Net.Http;

namespace Reel;

// Only the public English edition. No cookies, profile paths, title IDs or analytics.
// This is an unsigned third-party data file, never an installer or executable.
internal static class DatabaseDownload
{
    private static readonly Uri Source=new("https://fvonline-db.bplaced.net/export/keydb_eng.zip");
    private const int MaxZip=64*1024*1024, MaxData=256*1024*1024;

    internal static async Task<DateTimeOffset?> FetchAsync(HttpMessageHandler? testHandler,string destination,
        DateTimeOffset? previous,IProgress<string>? progress,CancellationToken cancel)
    {
        using var client=new HttpClient(testHandler??new HttpClientHandler
            {AllowAutoRedirect=false,UseCookies=false},disposeHandler:testHandler==null);
        using var request=new HttpRequestMessage(HttpMethod.Get,Source);
        request.Headers.UserAgent.ParseAdd("Reel/1.4.0");
        request.Headers.IfModifiedSince=previous;
        progress?.Report("Checking FindVUK for the latest English database…");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if(response.StatusCode==HttpStatusCode.NotModified && previous!=null)return null;
        if(response.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException("Unexpected response from FindVUK.");
        var headers=response.Content.Headers;
        if(headers.LastModified is not {} version || version<previous ||
            headers.ContentLength is >MaxZip or 0 || headers.ContentEncoding.Count!=0)
            throw new InvalidDataException();
        if(version==previous)return null;

        using var zip=new MemoryStream((int)(headers.ContentLength??0));
        await using(var network=await response.Content.ReadAsStreamAsync(cancel))
        {
            byte[] buffer=new byte[128*1024];
            for(int count;(count=await network.ReadAsync(buffer,cancel))!=0;)
            {
                if(zip.Length+count>MaxZip)throw new InvalidDataException();
                zip.Write(buffer,0,count);
                progress?.Report($"Downloading from FindVUK… {zip.Length/1048576d:0.0} MB");
            }
        }
        if(headers.ContentLength is long expected && zip.Length!=expected)throw new InvalidDataException();
        progress?.Report("Checking the downloaded database…");
        zip.Position=0;
        using var archive=new ZipArchive(zip,ZipArchiveMode.Read);
        if(archive.Entries.Count!=1)throw new InvalidDataException();
        var entry=archive.Entries[0];
        if(!string.Equals(entry.FullName,"KEYDB.cfg",StringComparison.OrdinalIgnoreCase) ||
            entry.Length is <=0 or >MaxData || entry.IsEncrypted ||
            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint)!=0 ||
            ((entry.ExternalAttributes>>16)&0xf000)==0xa000)
            throw new InvalidDataException();

        // Never extract archive paths. Stop even if a forged directory record
        // understates the uncompressed length. No database text goes into errors.
        using var source=entry.Open();
        using var file=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        byte[] chunk=new byte[128*1024];
        uint crc=uint.MaxValue;
        int prefix=0;
        bool title=false;
        while(true)
        {
            cancel.ThrowIfCancellationRequested();
            int n=source.Read(chunk);
            if(n==0)break;
            if(file.Length+n>entry.Length || chunk.AsSpan(0,n).Contains((byte)0))throw new InvalidDataException();
            for(int i=0;i<n;i++)
            {
                var b=chunk[i];
                crc=CrcTable[(byte)(crc^b)]^(crc>>8);
                // Recognize a disc identifier and title delimiter, without parsing keys.
                if(!title)title=IsTitle(ref prefix,b);
            }
            file.Write(chunk,0,n);
        }
        if(file.Length!=entry.Length || ~crc!=entry.Crc32 || !title)throw new InvalidDataException();
        file.Flush(true);
        return version;
    }

    private static bool IsTitle(ref int prefix,byte b)
    {
        char c=(char)b;
        if(c is '\r' or '\n'){prefix=0;return false;}
        if((prefix==0 || prefix==42) && c is ' ' or '\t')return false;
        if(prefix==42 && c=='=')return true;
        bool valid=prefix switch { 0=>c=='0',1=>c is 'x' or 'X',>=2 and <42=>char.IsAsciiHexDigit(c),_=>false };
        prefix=valid?prefix+1:-1;
        return false;
    }

    private static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(i=>{
        uint value=(uint)i;
        for(int bit=0;bit<8;bit++)value=(value>>1)^((value&1)==1?0xedb88320u:0);
        return value;
    }).ToArray();
}
