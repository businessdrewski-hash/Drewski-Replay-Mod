using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace Drewski.Replay {
internal sealed class AppUpdates : IDisposable {
    internal const string RepositoryUrl = "https://github.com/businessdrewski-hash/Drewski-Replay-Mod";
    readonly UpdateManager manager;
    readonly Func<bool> jobRunning;
    readonly Action changed;
    readonly Action<string> log;
    readonly Func<VelopackAsset,Uri> releaseNotesUrl;
    readonly Action<VelopackAsset> apply;
    readonly DispatcherTimer timer = new DispatcherTimer();
    readonly CancellationTokenSource cancellation = new CancellationTokenSource();
    UpdateInfo available;
    VelopackAsset pending;
    bool busy, closed, started;
    public string Status { get; private set; }
    public bool HasError { get; private set; }
    public string ButtonText {
        get { return pending != null ? "Restart & apply" : available != null ? "Download update" : "Check for updates"; }
    }
    public bool CanAct {
        get { return !closed && manager.IsInstalled && !busy && (pending == null || !jobRunning()); }
    }
    public bool IsInstalled { get { return manager.IsInstalled; } }
    public Uri ReleaseNotesUrl {
        get { return releaseNotesUrl(pending ?? (available==null ? null : available.TargetFullRelease)); }
    }

    public AppUpdates(UpdateManager manager,Func<bool> jobRunning,Action changed,Action<string> log,Func<VelopackAsset,Uri> releaseNotesUrl,Action<VelopackAsset> apply=null) {
        this.manager=manager; this.jobRunning=jobRunning; this.changed=changed; this.log=log;
        this.releaseNotesUrl=releaseNotesUrl;
        this.apply=apply ?? delegate(VelopackAsset asset) { manager.ApplyUpdatesAndRestart(asset); };
        Status="Install the app to enable updates.";
        timer.Interval=TimeSpan.FromHours(1);
        timer.Tick+=async delegate { await CheckAsync(); };
    }
    public static AppUpdates Create(Func<bool> jobRunning,Action changed,Action<string> log) {
        var source=new ReleaseSource();
        return new AppUpdates(new UpdateManager(source),jobRunning,changed,log,source.GetReleaseNotesUrl);
    }
    public async Task StartAsync() {
        if(started || closed)return;
        started=true;
        try {
            if(!manager.IsInstalled){Refresh();return;}
            pending=manager.UpdatePendingRestart;
            timer.Start();
            await CheckAsync();
        } catch(Exception e) { Fail("Could not initialize updates",e); }
    }
    public async Task CheckAsync() {
        if(closed || busy || !manager.IsInstalled)return;
        busy=true;
        if(pending==null){Status="Checking for updates...";HasError=false;}
        Refresh();
        try {
            var update=await manager.CheckForUpdatesAsync();
            if(closed)return;
            if(update!=null)available=update;
            HasError=false;
            Status=pending!=null ? ReadyMessage() : available!=null
                ? "Version "+available.TargetFullRelease.Version+" is available."
                : "Up to date ("+manager.CurrentVersion+").";
        } catch(Exception e) { Fail("Update check failed",e); }
        finally {busy=false;Refresh();}
    }
    public async Task ActAsync() {
        if(closed || busy || !manager.IsInstalled)return;
        if(pending!=null) {
            if(jobRunning()){Status="Finish the active job before restarting.";Refresh();return;}
            busy=true;HasError=false;Status="Restarting to apply the update...";Refresh();
            try {apply(pending);}
            catch(Exception e){busy=false;Fail("Could not apply update",e);}
            return;
        }
        if(available==null){await CheckAsync();return;}
        busy=true;HasError=false;Status="Downloading update...";Refresh();
        bool downloading=true;
        IProgress<int> progress=new Progress<int>(delegate(int value) {
            if(closed || !downloading)return;
            Status="Downloading update... "+value+"%";Refresh();
        });
        try {
            await manager.DownloadUpdatesAsync(available,progress.Report,cancellation.Token);
            if(closed)return;
            pending=available.TargetFullRelease;
            Status=ReadyMessage();
        } catch(OperationCanceledException e) {
            if(!closed)Fail("Update download cancelled",e);
        } catch(Exception e) { Fail("Update download failed",e); }
        finally {downloading=false;busy=false;Refresh();}
    }
    string ReadyMessage(){return "Version "+pending.Version+" is ready. Restart to apply.";}
    void Fail(string message,Exception e) {
        if(closed)return;
        HasError=true;
        Status=message+". "+(pending!=null ? "The downloaded update is still ready. " : "")+"Try again.";
        log(message+": "+e.GetBaseException().Message);
        Refresh();
    }
    public void Refresh(){if(!closed)changed();}
    public void Dispose() {
        if(closed)return;
        closed=true;timer.Stop();cancellation.Cancel();cancellation.Dispose();
    }

    sealed class ReleaseSource : GithubSource {
        VelopackAsset[] assets=new VelopackAsset[0];

        public ReleaseSource() : base(RepositoryUrl,null,false) { }

        public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger,string appId,string channel,Guid? stagingId=null,VelopackAsset latestLocalRelease=null) {
            var feed=await base.GetReleaseFeed(logger,appId,channel,stagingId,latestLocalRelease).ConfigureAwait(false);
            assets=feed.Assets;
            return feed;
        }

        public Uri GetReleaseNotesUrl(VelopackAsset asset) {
            if(asset==null)return null;
            var remote=asset as GitBaseAsset;
            if(remote!=null)return GetGithubReleaseUrl(remote);
            // A pending package found on disk has no GitHub metadata.
            return assets.OfType<GitBaseAsset>()
                .Where(entry=>entry.Type==asset.Type && entry.Version==asset.Version &&
                    String.Equals(entry.FileName,asset.FileName,StringComparison.OrdinalIgnoreCase))
                .Select(GetGithubReleaseUrl).FirstOrDefault(url=>url!=null);
        }

        Uri GetGithubReleaseUrl(GitBaseAsset entry) {
            // The .NET Framework compiler needs the explicit getter for this init-only property.
            var asset=entry.get_Release().Assets.FirstOrDefault(file=>String.Equals(file.Name,entry.FileName,StringComparison.OrdinalIgnoreCase));
            Uri download;
            if(asset==null || !Uri.TryCreate(asset.BrowserDownloadUrl,UriKind.Absolute,out download))return null;
            var path=download.GetLeftPart(UriPartial.Path);
            var prefix=RepositoryUrl+"/releases/download/";
            if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return null;
            int tagEnd=path.IndexOf('/',prefix.Length);
            return tagEnd>prefix.Length ? new Uri(RepositoryUrl+"/releases/tag/"+path.Substring(prefix.Length,tagEnd-prefix.Length)) : null;
        }
    }
}
}
