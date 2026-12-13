namespace Reel;

internal abstract class TaskWindow : Form
{
    protected readonly Button primary;
    protected readonly Button cancel;
    protected readonly Label status;
    protected readonly ProgressBar progress;
    protected CancellationTokenSource? job;

    protected TaskWindow(string title,int height)
    {
        Text=title+" — Reel";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font=Ui.Font(10);
        AutoScaleDimensions=new SizeF(96,96);
        AutoScaleMode=AutoScaleMode.Dpi;
        ClientSize=new Size(540,height);
        StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=false;
        BackColor=Ui.Ink;
        ForeColor=Ui.Bright;
        status=Caption("",height-149,68);
        progress=new ProgressBar {Bounds=new Rectangle(28,height-80,484,4),Visible=false,
            Style=ProgressBarStyle.Marquee,MarqueeAnimationSpeed=20};
        Controls.Add(progress);
        primary=ActionButton(true,326,186);
        cancel=ActionButton(false,200,116);
        cancel.Text="Cancel";
        cancel.Click+=(_,_)=>Close();
        CancelButton=cancel;
        AcceptButton=primary;
        Button ActionButton(bool main,int x,int width)
        {
            var b=new Button{Bounds=new Rectangle(x,height-60,width,36),FlatStyle=FlatStyle.Flat,
                BackColor=main?Ui.Accent:Ui.Hover,ForeColor=main?Ui.Ink:Ui.Bright,
                UseVisualStyleBackColor=false,Cursor=Cursors.Hand,Font=Ui.Font(10,true)};
            b.FlatAppearance.BorderSize=0;
            Controls.Add(b);
            return b;
        }
    }

    protected Label Caption(string text,int top,int height,bool heading=false)
    {
        var label=new Label{Text=text,Bounds=new Rectangle(26,top,488,height),UseMnemonic=false,
            AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,
            Font=heading?Ui.Font(16,true):Font,ForeColor=heading?Ui.Bright:Ui.Muted};
        Controls.Add(label);
        return label;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(job!=null)
        {
            e.Cancel=true;
            cancel.Enabled=false;
            status.Text="Canceling…";
            job.Cancel();
            return;
        }
        base.OnFormClosing(e);
    }

    protected async Task Perform(Func<CancellationToken,Task> run,bool closeOnSuccess=true)
    {
        if(job!=null)return;
        using var cts=job=new CancellationTokenSource();
        primary.Enabled=false;
        progress.Visible=true;
        status.ForeColor=Ui.Muted;
        status.Text="Preparing…";
        try
        {
            await run(cts.Token);
            job=null;
            if(closeOnSuccess)DialogResult=DialogResult.OK;
        }
        catch(OperationCanceledException) when(cts.IsCancellationRequested)
        {
            job=null;
            DialogResult=DialogResult.Cancel;
        }
        catch(Exception ex)
        {
            status.ForeColor=Ui.Accent;
            status.Text=ex.Message;
        }
        finally
        {
            job=null;
            primary.Enabled=cancel.Enabled=true;
            progress.Visible=false;
        }
    }
}

internal sealed class SetupWindow : TaskWindow
{
    internal SetupWindow() : base("Set up playback",290)
    {
        StartPosition=FormStartPosition.CenterScreen;
        Caption("Welcome to Reel",18,42,true);
        Caption("Reel needs five playback packages from NuGet and MSYS2. Download them once to watch files and discs offline.",65,58);
        status.Text="About 199 MB to download. Allow 500 MB free in this folder. Reel verifies each package before extracting it.";
        primary.Text="Download and open";
        primary.Click+=async (_,_)=>await Perform(token=>DependencyInstaller.InstallAsync(
            AppContext.BaseDirectory,new Progress<string>(text=>{if(job!=null && !token.IsCancellationRequested)status.Text=text;}),token));
    }
}
