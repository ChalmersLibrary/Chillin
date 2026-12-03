namespace Chalmers.ILL.MediaItems
{
    // The URL a media item is served at. Shared by BlobStorageMediaItemManager and
    // FileMediaItemManager while both existed (fas 6, isolerat läge steg A); the URLs Blob Storage
    // handed out are stored in the orders, so FileMediaItemManager must keep producing the same ones.
    // The path is the legacy Umbraco surface alias (RouteConfig.cs's LegacyUmbracoSurfaceAlias),
    // which must be preserved permanently - see MediaItemSurfaceController.
    public static class MediaItemUrlBuilder
    {
        public static string Build(string baseUrl, string mediaItemId) =>
            baseUrl + "umbraco/surface/MediaItemSurface/GetMediaItem/" + mediaItemId;
    }
}
