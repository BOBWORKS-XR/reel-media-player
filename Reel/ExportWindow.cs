using Reel.Export;
using Reel.Optical;

namespace Reel;

internal sealed partial class MainWindow
{
    private ExportWindow? exportWindow;
    private Action BeginExportScan(string root)
    {
        if(string.Equals(current?.OpticalRoot,root,StringComparison.OrdinalIgnoreCase) ||
           pendingRoots.Contains(root,StringComparer.OrdinalIgnoreCase))
            throw new IOException("Close Export and press Ctrl+S to stop playback before selecting this drive.");
        if(!ReleaseOf(root).IsCompleted)
            throw new IOException("Reel is still releasing this drive. Wait for the previous read to finish and try again.");
        return TrackRead([root]);
    }
    private void OpenExport()
    {
        if(exportWindow!=null || closing)return;
        using var form=new ExportWindow(current,state.Title,BeginExportScan);
        exportWindow=form;
        try {form.ShowDialog(this);}
        finally {exportWindow=null;}
    }
}

internal sealed class ExportWindow : TaskWindow
{
    // Keep the native combo box for keyboard navigation and accessibility.
    // OwnerDrawFixed supplies the rows, but Windows still paints a light
    // border and arrow on the closed field. Draw its face on screen and in print.
    private sealed class ExportChoice : ComboBox
    {
        internal ExportChoice()
        {
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool field=(e.State&DrawItemState.ComboBoxEdit)!=0;
            bool selected=!field && (e.State&DrawItemState.Selected)!=0;
            PaintRow(e.Graphics,e.Bounds,e.Index,field,selected);
        }

        private void PaintRow(Graphics g,Rectangle bounds,int index,bool field,bool selected)
        {
            using var background=new SolidBrush(selected?Ui.Edge:field?Ui.Hover:Ui.Bar);
            g.FillRectangle(background,bounds);
            if(selected)
            {
                using var accent=new SolidBrush(Ui.Accent);
                g.FillRectangle(accent,bounds.Left,bounds.Top,this.U(3),bounds.Height);
            }
            if(index<0 || index>=Items.Count)return;
            var text=Rectangle.Inflate(bounds,-this.U(11),0);
            if(field)text.Width-=this.U(24);
            TextRenderer.DrawText(g,GetItemText(Items[index]),Font,text,Enabled?Ui.Bright:Ui.Muted,
                TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|
                TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            PaintRow(g,ClientRectangle,SelectedIndex,true,false);
            using var outline=new Pen(Focused?Ui.Accent:Ui.Edge);
            g.DrawRectangle(outline,0,0,Width-1,Height-1);
            g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var arrow=new Pen(Enabled?Ui.Bright:Ui.Muted,this.U(1.5f));
            int x=Width-this.U(17),y=Height/2,d=this.U(4);
            g.DrawLines(arrow,new Point[]{new(x-d,y-d/2),new(x,y+d/2),new(x+d,y-d/2)});
        }
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override void OnSelectedIndexChanged(EventArgs e){base.OnSelectedIndexChanged(e);Invalidate();}
        protected override void OnDropDownClosed(EventArgs e){base.OnDropDownClosed(e);Invalidate();}
    }

    private sealed record SourceRow(string Label,ExportSource Source,double Seconds=0)
    {
        public override string ToString()=>Label;
    }
    private sealed record Preset(string Label,string Hint,string Suffix,ExportFormat Format=ExportFormat.Mkv,StereoLayout? Layout=null)
    {
        public override string ToString()=>Label;
    }
    private readonly ComboBox titles,formats;
    private readonly Label filename,description;
    private readonly Button file,disc;
    private readonly Func<string,Action> beginScan;
    private bool probing,finished;
    private CancellationTokenSource? catalog;
    private int revision;
    private string basename="Video";
    internal string? PhysicalRoot {get;private set;}

    internal ExportWindow(Item? item,int currentTitle,Func<string,Action> beginDriveScan) : base("Export",447)
    {
        beginScan=beginDriveScan;
        Caption("Export",15,40,true).Width=205;
        file=Picker("Choose file",247,123);
        disc=Picker("Disc or folder",380,132);
        filename=Caption("Select a media file or a complete disc folder.",59,31);
        Caption("Source title",98,24);
        titles=Choices(125);
        Caption("Output format",166,24);
        formats=Choices(193);
        description=Caption("",227,68);
        status.Text="Only export material you have permission to copy.";
        primary.Text="Choose location…";
        primary.Enabled=false;
        formats.SelectedIndexChanged+=(_,_)=>description.Text=(formats.SelectedItem as Preset)?.Hint??"";
        primary.Click+=async (_,_)=>await Save();
        file.Click+=async (_,_)=>{
            using var dialog=new OpenFileDialog{Title="Choose a local video or audio file",Filter=Sources.Filter(false),RestoreDirectory=true};
            if(dialog.ShowDialog(this)==DialogResult.OK)
            {
                string path=dialog.FileName;
                await Pick(path,false);
            }
        };
        disc.Click+=async (_,_)=>{
            using var dialog=new FolderBrowserDialog{Description="Choose a disc drive, DVD folder or Blu-ray folder",UseDescriptionForTitle=true};
            if(dialog.ShowDialog(this)==DialogResult.OK)await Pick(dialog.SelectedPath,true);
        };
        Shown+=async (_,_)=>{
            if(item==null)return;
            await Pick(item.Path,item.Disc!=null,currentTitle,item.OpticalRoot);
        };
        Button Picker(string text,int x,int width)
        {
            var b=new Button{Bounds=new Rectangle(x,20,width,32),Text=text,FlatStyle=FlatStyle.Flat,
                ForeColor=Ui.Bright,BackColor=Ui.Hover,UseVisualStyleBackColor=false,Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;
            Controls.Add(b);
            return b;
        }
        ComboBox Choices(int y)
        {
            var box=new ExportChoice{Bounds=new Rectangle(28,y,484,30),Font=Ui.Font(11),DropDownStyle=ComboBoxStyle.DropDownList,
                FlatStyle=FlatStyle.Flat,ForeColor=Ui.Bright,BackColor=Ui.Hover,MaxDropDownItems=12,
                DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=25};
            Controls.Add(box);
            return box;
        }
    }

    private void ClearSource()
    {
        titles.Items.Clear();formats.Items.Clear();description.Text="";
        primary.Enabled=false;
        PhysicalRoot=null;
    }
    internal void DiscChanged()
    {
        revision++;
        catalog?.Cancel();
        job?.Cancel();
        ClearSource();
        status.Text="The disc changed. Choose the new disc to continue.";
    }
    private void Edit(bool enabled)
    {
        file.Enabled=disc.Enabled=titles.Enabled=formats.Enabled=enabled;
        primary.Enabled=enabled && titles.SelectedIndex>=0 && formats.SelectedIndex>=0;
    }
    private async Task Pick(string path,bool folder,int title=-1,string? knownDrive=null)
    {
        ClearSource();
        int request=++revision;
        filename.Text=path;
        status.ForeColor=Ui.Muted;
        status.Text="Checking the source…";
        probing=true;
        using var scan=catalog=new CancellationTokenSource();
        Action? releaseRead=null;
        Edit(false);
        try
        {
            string root=Path.GetPathRoot(path)??"";
            if(knownDrive!=null || (root.Length==3 && new DriveInfo(root).DriveType==DriveType.CDRom))
            {
                PhysicalRoot=root;
                releaseRead=beginScan(root);
            }
            var result=await Task.Run(()=>Catalog(path,folder,scan.Token));
            if(IsDisposed || revision!=request)return;
            basename=result.Name;
            filename.Text=result.Name;
            titles.Items.AddRange(result.Rows);
            titles.SelectedIndex=title>=0 && result.Rows[0].Source.DvdTitle!=null && title<result.Rows.Length ? title:0;
            formats.Items.Add(new Preset("MKV   ·   Original quality","Copy compatible video, audio and subtitle tracks without re-encoding. Requires FFmpeg and FFprobe.","original"));
            formats.Items.Add(new Preset("MP4   ·   H.264 and AAC","Convert to 8-bit H.264 and AAC for compatibility. Subtitles are omitted. Use MKV to preserve HDR video.","h264",ExportFormat.Mp4));
            if(result.Rows[0].Source.BluRayPlaylist!=null && !result.Marked)
            {
                void Stereo(string label,string suffix,StereoLayout layout)=>formats.Items.Add(new Preset(label,
                    "Requires a 3D Blu-ray playlist with both MVC views and bdtools 0.22.0 for Windows x64. Saves a stereo MKV.",suffix,Layout:layout));
                Stereo("3D MKV   ·   Full side by side (SBS)","full-sbs",StereoLayout.FullSbs);
                Stereo("3D MKV   ·   Half side by side (SBS)","half-sbs",StereoLayout.HalfSbs);
                Stereo("3D MKV   ·   Full over / under (OU)","full-ou",StereoLayout.FullOu);
                Stereo("3D MKV   ·   Half over / under (OU)","half-ou",StereoLayout.HalfOu);
            }
            formats.SelectedIndex=0;
            status.Text=result.Marked
                ? "Only export material you have permission to copy. Reading this disc depends on your drive and playback configuration."
                : "Choose a new file on this PC or a network share. Existing files are never replaced.";
        }
        catch(Exception ex)
        {
            if(!IsDisposed && revision==request){status.Text=ex.Message;status.ForeColor=Ui.Accent;}
        }
        finally
        {
            // Cancel closes the dialog immediately. The parent keeps the drive
            // busy until the catalog worker returns from Windows.
            releaseRead?.Invoke();
            catalog=null;
            probing=false;
            if(!IsDisposed)Edit(true);
        }
    }

    private static (string Name,SourceRow[] Rows,bool Marked) Catalog(string path,bool folder,CancellationToken token)
    {
        if(!folder && Path.GetExtension(path).ToLowerInvariant() is not (".ifo" or ".bdmv" or ".bdm"))
        {
            var source=new ExportSource(path);
            MediaExport.ValidateSource(source);
            return (Path.GetFileName(path),[new SourceRow("Entire file",source)],false);
        }
        var media=Discs.Probe(path);
        if(media.Warning!=null)throw new IOException(media.Warning);
        if(media.HasProtectionIndicators && !MediaExport.CanReadMarkedDisc(media.IsPhysical,media.Kind==DiscKind.BluRay,false))
            throw new IOException("Select the Blu-ray drive or choose an unprotected folder.");
        var rows=new List<SourceRow>();
        if(media.Kind==DiscKind.Dvd)
        {
            var durations=DvdTitles.ReadDurations(media.Root);
            for(int i=1;i<=Math.Max(1,durations.Length);i++)
            {
                string length=i<=durations.Length && durations[i-1]>0?"   ·   "+TimeSpan.FromMilliseconds(durations[i-1]).ToString(@"h\:mm\:ss"):"";
                rows.Add(new SourceRow($"DVD title {i}{length}",new ExportSource(media.Root,DvdTitle:i)));
            }
        }
        else if(media.Kind==DiscKind.BluRay)
        {
            var list=Directory.EnumerateFiles(Path.Combine(media.Root,"BDMV","PLAYLIST"),"?????.mpls")
                .Select(Path.GetFileNameWithoutExtension).Where(s=>s?.Length==5 && s.All(char.IsAsciiDigit)).Order().ToArray();
            foreach(var id in list)
            {
                token.ThrowIfCancellationRequested();
                int playlist=int.Parse(id!,System.Globalization.CultureInfo.InvariantCulture);
                var source=new ExportSource(media.Root,BluRayPlaylist:playlist);
                if(rows.Count==0)MediaExport.ValidateSource(source);
                try
                {
                    var timing=BluRayTiming.Read(media.Root,playlist);
                    var duration=TimeSpan.FromSeconds(timing.Seconds);
                    string chapters=timing.Chapters==1?"1 chapter":$"{timing.Chapters} chapters";
                    rows.Add(new SourceRow($"Playlist {id}.mpls   ·   {(int)duration.TotalHours}:{duration:mm\\:ss}   ·   {chapters}",
                        source,timing.Seconds));
                }
                catch(InvalidDataException)
                {
                    // A broken bonus playlist need not hide a playable feature.
                    rows.Add(new SourceRow($"Playlist {id}.mpls   ·   Timing unavailable",source));
                }
            }
            rows=rows.OrderByDescending(row=>row.Seconds).ToList();
        }
        if(rows.Count==0)throw new IOException("Select a complete DVD or Blu-ray folder with a playable title.");
        bool marked=media.Kind==DiscKind.BluRay && MediaExport.ValidateSource(rows[0].Source);
        return (media.Label,rows.ToArray(),marked);
    }

    private async Task Save()
    {
        if(finished){DialogResult=DialogResult.OK;return;}
        if(probing || job!=null || titles.SelectedItem is not SourceRow row || formats.SelectedItem is not Preset preset)return;
        string ext=preset.Format==ExportFormat.Mp4?"mp4":"mkv";
        string stem=row.Source.DvdTitle==null && row.Source.BluRayPlaylist==null?Path.GetFileNameWithoutExtension(basename):basename;
        string safeName=new(stem.Where(c=>!Path.GetInvalidFileNameChars().Contains(c)).Take(128).ToArray());
        using var choose=new SaveFileDialog{Title="Save export",FileName=$"{safeName} - {preset.Suffix}.{ext}",
            DefaultExt=ext,Filter=$"{ext.ToUpperInvariant()} video|*.{ext}",OverwritePrompt=false,RestoreDirectory=true};
        int request=revision;
        if(choose.ShowDialog(this)!=DialogResult.OK || request!=revision)return;
        Edit(false);
        cancel.Text="Cancel export";
        string output=choose.FileName;
        await Perform(async token=>{
            var report=new Progress<TimeSpan>(time=>{
                if(job!=null && !token.IsCancellationRequested)
                    status.Text=row.Seconds>0
                        ? $"Exporting   ·   {time:hh\\:mm\\:ss} of {TimeSpan.FromSeconds(row.Seconds):hh\\:mm\\:ss}"
                        : $"Exporting   ·   {time:hh\\:mm\\:ss} processed";
            });
            if(preset.Layout is {} stereo)await StereoExport.RunAsync(row.Source,output,stereo,report,token);
            else await MediaExport.RunAsync(row.Source,output,preset.Format,report,token);
            finished=true;
            status.Text="Saved to "+output;
            status.ForeColor=Ui.Bright;
            primary.Text="Done";
            cancel.Visible=false;
        },closeOnSuccess:false);
        if(!finished && !IsDisposed){cancel.Text="Cancel";Edit(true);}
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if(e.Cancel && job?.IsCancellationRequested==true && PhysicalRoot!=null)
            status.Text="Canceling. Waiting for Windows to release the drive. A damaged disc can cause repeated read attempts.";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        revision++;
        catalog?.Cancel();
        base.OnFormClosed(e);
    }
}
