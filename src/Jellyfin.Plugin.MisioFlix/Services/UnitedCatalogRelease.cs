using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.MisioFlix.Services;

public sealed partial class UnitedCatalogStore
{
    private static readonly SemaphoreSlim ReleaseGate=new(1,1);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> CheckedReleases=new(StringComparer.Ordinal);
    internal async Task EnsureReleaseBackupAsync(string release,CancellationToken cancel)
    {
        if(!Version.TryParse(release,out _))throw new ArgumentException("Invalid United release");
        if(CheckedReleases.TryGetValue(_directory,out var cached)&&cached==release)return;
        await ReleaseGate.WaitAsync(cancel).ConfigureAwait(false);var acquired=0;
        try
        {
            if(CheckedReleases.TryGetValue(_directory,out cached)&&cached==release)return;
            foreach(var gate in ScopeGates){await gate.WaitAsync(cancel).ConfigureAwait(false);acquired++;}
            await DiskGate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(_directory);
                if(!OperatingSystem.IsWindows())File.SetUnixFileMode(_directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                var marker=Path.Combine(_directory,"release.txt");var previous=File.Exists(marker)?File.ReadAllText(marker).Trim():"unversioned";
                if(previous!=release)
                {
                    if(File.Exists(DatabasePath))
                    {
                        if(!Version.TryParse(previous,out _))previous="unversioned";
                        var backups=Path.Combine(_directory,"backups");Directory.CreateDirectory(backups);
                        if(!OperatingSystem.IsWindows())File.SetUnixFileMode(backups,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
                        var target=Path.Combine(backups,previous+"-to-"+release+".db");
                        if(!File.Exists(target))
                        {
                            var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                            try
                            {
                                using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=DatabasePath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString()))
                                using(var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Pooling=false}.ToString()))
                                {
                                    source.Open();copy.Open();if(!OperatingSystem.IsWindows())File.SetUnixFileMode(temp,UnixFileMode.UserRead|UnixFileMode.UserWrite);
                                    source.BackupDatabase(copy);ValidateRestoreDatabase(copy);
                                }
                                cancel.ThrowIfCancellationRequested();File.Move(temp,target,false);
                            }
                            finally{File.Delete(temp);}
                        }
                        else
                        {
                            using var copy=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=target,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());copy.Open();
                            ValidateRestoreDatabase(copy);
                        }
                    }
                    var tmp=marker+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{await File.WriteAllTextAsync(tmp,release,cancel).ConfigureAwait(false);File.Move(tmp,marker,true);}
                    finally{File.Delete(tmp);}
                }
                CheckedReleases[_directory]=release;
            }
            finally{DiskGate.Release();}
        }
        finally{for(var i=acquired-1;i>=0;i--)ScopeGates[i].Release();ReleaseGate.Release();}
    }
}
