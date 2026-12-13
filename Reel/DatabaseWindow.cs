namespace Reel;

internal sealed class DatabaseWindow : TaskWindow
{
    private readonly DiscDatabase database;
    private readonly bool firstRun;
    private readonly CheckBox consent,automatic;
    private readonly Label details;
    private readonly Button disable;
    private bool Accepted=>database.Choice is DatabaseChoice.Manual or DatabaseChoice.Automatic;

    internal DatabaseWindow(DiscDatabase database,bool firstRun) : base("Disc database",425)
    {
        this.database=database;
        this.firstRun=firstRun;
        if(firstRun)StartPosition=FormStartPosition.CenterScreen;
        Caption("Optional Blu-ray database",15,40,true);
        Caption("FindVUK provides playback keys for some Blu-ray and 4K UHD discs. Local law may restrict their use, even on discs you own.",57,48);
        Caption("Reel downloads its own copy directly from FindVUK. Your existing database stays untouched. Coverage varies by disc edition.",105,48);
        Controls.Add(new Panel{Bounds=new Rectangle(28,164,484,1),BackColor=Ui.Edge});
        consent=Option("I own the discs I’ll play and may legally use these keys.",176,56,0);
        details=Caption("",176,56);
        automatic=Option("Check for updates at startup, at most once a day",235,36,1);
        automatic.Checked=true;
        disable=new Button{Bounds=new Rectangle(28,365,160,36),Text="Disable database",TabIndex=2,
            FlatStyle=FlatStyle.Flat,ForeColor=Ui.Bright,BackColor=Ui.Hover,
            UseVisualStyleBackColor=false,Cursor=Cursors.Hand};
        disable.FlatAppearance.BorderSize=0;
        Controls.Add(disable);
        cancel.TabIndex=3;
        primary.TabIndex=4;
        primary.EnabledChanged+=(_,_)=>primary.BackColor=primary.Enabled?Ui.Accent:Ui.Muted;
        consent.CheckedChanged+=(_,_)=>primary.Enabled=consent.Checked;
        automatic.Click+=(_,_)=>{
            if(!Accepted)return;
            try {database.SetAutomatic(automatic.Checked);}
            catch(Exception)
            {
                Render();
                Issue("Reel couldn’t save your update preference. Try again.");
            }
        };
        disable.Click+=(_,_)=>{
            try {database.Disable();Close();}
            catch(Exception){Issue("Reel couldn’t disable the database. Try again.");}
        };
        primary.Click+=async (_,_)=>await Download();
        Render();
        if(Accepted && !string.IsNullOrWhiteSpace(database.LastIssue))Issue(database.LastIssue);

        CheckBox Option(string text,int top,int height,int index)
        {
            var box=new CheckBox{Bounds=new Rectangle(28,top,484,height),Text=text,TabIndex=index,
                Cursor=Cursors.Hand,UseMnemonic=false,ForeColor=Ui.Bright,BackColor=Ui.Ink};
            Controls.Add(box);
            return box;
        }
    }

    private void Render()
    {
        database.Reload();
        bool accepted=Accepted;
        consent.Checked=false;
        consent.Visible=!accepted;
        details.Visible=disable.Visible=accepted;
        consent.Enabled=disable.Enabled=true;
        details.Text="Only use the database for discs you own and have permission to play. Disabling it stops updates and leaves the file on this PC.";
        if(accepted)automatic.Checked=database.Choice==DatabaseChoice.Automatic;
        automatic.Enabled=true;
        primary.Enabled=accepted || consent.Checked;
        primary.Text=accepted?(database.HasInstall?"Check now":"Retry download"):"Download database";
        cancel.Text=firstRun && !accepted?"Skip":"Close";
        status.ForeColor=Ui.Muted;
        status.Text=!accepted?"You can keep your current setup and enable this feature later.":
            !database.HasInstall?"Reel hasn’t installed a copy yet.":
            database.InstalledUtc is { } time?$"Reel’s copy was last updated on {time.ToLocalTime():g}.":"Reel’s copy is active.";
    }

    private void Issue(string message)
    {
        status.ForeColor=Ui.Accent;
        status.Text=message;
    }

    private async Task Download()
    {
        bool acknowledged=consent.Visible && consent.Checked;
        if(job!=null || (!Accepted && !acknowledged))return;
        consent.Enabled=automatic.Enabled=disable.Enabled=false;
        cancel.Text="Cancel";
        bool success=false;
        await Perform(async token=>{
            var feedback=new Progress<string>(text=>{
                if(job?.Token==token && !token.IsCancellationRequested)status.Text=text;
            });
            await database.RefreshAsync(automatic.Checked,feedback,token,acknowledged);
            success=true;
        },firstRun);
        if(IsDisposed || DialogResult!=DialogResult.None)return;
        string message=status.Text;
        Render();
        if(!success)Issue(message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(job==null && firstRun && database.Choice==DatabaseChoice.Undecided)
        {
            // Closing the optional setup must never block normal playback.
            try {database.Disable();}
            catch(Exception){ }
        }
        base.OnFormClosing(e);
    }
}
