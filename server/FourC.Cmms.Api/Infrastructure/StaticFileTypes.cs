using Microsoft.AspNetCore.StaticFiles;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>The content types the app's own files are served with: the framework's, plus the map's fallback glyph file (<c>.pbf</c>, 0.42.0), which it would otherwise refuse.</summary>
internal static class StaticFileTypes
{
    public static FileExtensionContentTypeProvider Provider()
    {
        var provider = new FileExtensionContentTypeProvider();
        provider.Mappings[".pbf"] = "application/x-protobuf";
        return provider;
    }
}
