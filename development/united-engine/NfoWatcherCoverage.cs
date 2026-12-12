namespace MisioFlix.United.Development;

// Registration coverage is only one prerequisite for source completeness.
// A local watcher can still miss filesystem events, especially on remote
// storage. This evidence never authorizes an engine checkpoint by itself.
internal sealed record NfoWatcherRegistration(string Configuration,string[] Roots,int MissingRoots,int FailedRoots,bool Ready);
internal sealed record NfoWatcherCoverage(bool RegistrationCurrent,int Roots,int MissingRoots,int FailedRoots,
    int Candidates,int Covered,int Outside,int UncertainPaths)
{
    internal bool AllCovered=>RegistrationCurrent&&MissingRoots==0&&FailedRoots==0&&Outside==0&&UncertainPaths==0&&Covered==Candidates;
}
internal static class NfoWatcherCoverageCheck
{
    internal static StringComparer PathComparer=>OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
    internal static string? Normalize(string? path)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        try{return Path.IsPathFullyQualified(path)?Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)):null;}
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){return null;}
    }
    private static bool Within(string root,string path)
    {
        var relative=Path.GetRelativePath(root,path);
        return relative!="."&&!Path.IsPathRooted(relative)&&relative!=".."&&
            !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)&&
            !relative.StartsWith(".."+Path.AltDirectorySeparatorChar,StringComparison.Ordinal);
    }
    // Check directory ancestors and existing file for links/reparse points.
    // Missing candidate files are legitimate dependencies; missing parents
    // are not treated as covered. Cache directories per single audit.
    internal static NfoWatcherCoverage Audit(NfoWatcherRegistration? registration,string configuration,
        IReadOnlyCollection<string> candidates,CancellationToken cancel=default,Func<bool>? stillCurrent=null)
    {
        cancel.ThrowIfCancellationRequested();
        var roots=registration?.Roots??Array.Empty<string>();
        var current=registration is {Ready:true}&&registration.Configuration==configuration&&
            (stillCurrent?.Invoke()??true);
        var directories=new Dictionary<string,bool>(PathComparer);
        bool PlainDirectory(string directory)
        {
            if(directories.TryGetValue(directory,out var known))return known;
            cancel.ThrowIfCancellationRequested();
            bool valid;
            try
            {
                var attr=File.GetAttributes(directory);
                valid=attr.HasFlag(FileAttributes.Directory)&&!attr.HasFlag(FileAttributes.ReparsePoint);
                if(valid&&Path.GetDirectoryName(directory) is string parent&&parent!=directory)
                    valid=PlainDirectory(parent);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){valid=false;}
            directories[directory]=valid;return valid;
        }
        int covered=0,outside=0,uncertain=0;
        var seen=new HashSet<string>(PathComparer);
        foreach(var raw in candidates)
        {
            cancel.ThrowIfCancellationRequested();
            var path=Normalize(raw);
            if(path is null||!Path.GetExtension(path).Equals(".nfo",StringComparison.OrdinalIgnoreCase)){uncertain++;continue;}
            if(!seen.Add(path))continue;
            if(!current||!roots.Any(root=>Within(root,path))){outside++;continue;}
            if(Path.GetDirectoryName(path) is not string directory||!PlainDirectory(directory)){uncertain++;continue;}
            try
            {
                var attr=File.GetAttributes(path);
                if(attr.HasFlag(FileAttributes.ReparsePoint)||attr.HasFlag(FileAttributes.Directory)){uncertain++;continue;}
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){uncertain++;continue;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){uncertain++;continue;}
            covered++;
        }
        current=current&&(stillCurrent?.Invoke()??true);
        return new(current,roots.Length,registration?.MissingRoots??0,registration?.FailedRoots??0,
            covered+outside+uncertain,covered,outside,uncertain);
    }
}
