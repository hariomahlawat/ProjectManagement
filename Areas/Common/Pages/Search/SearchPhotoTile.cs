using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using ProjectManagement.Features.MediaLibrary.Services;
using ProjectManagement.Services.SearchV2.Query;
using ProjectManagement.Utilities;

namespace ProjectManagement.Areas.Common.Pages.Search;

/// <summary>
/// One photo on the Search page. The picture opens in the shared full-screen viewer; the name
/// opens the project, visit, activity or event it belongs to.
/// </summary>
public sealed record SearchPhotoTile(
    int Rank,
    string Key,
    string ThumbnailUrl,
    string DisplayUrl,
    string? OriginalUrl,
    string? DownloadUrl,
    string? RecordUrl,
    string RecordName,
    string Kind,
    string Date,
    string? Caption,
    string? Tagged = null)
{
    public static SearchPhotoTile From(SearchPhoto photo, IUrlHelper url)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(url);

        var item = photo.Item;
        // The same addresses as the Photos page, so each picture keeps its own page's access check.
        var addresses = MediaLibraryItemAddressResolver.Resolve(
            item,
            (page, values) =>
            {
                // Search is in the Common area; pages outside an area must say so.
                var route = new RouteValueDictionary(values);
                route.TryAdd("area", string.Empty);
                return url.Page(page, route);
            },
            path => url.Content(path));
        var name = MediaCollectionTitleFormatter.FormatCollectionTitle(item.Origin, item.ContextTitle);
        var caption = MediaDisplayMetadataFormatter
            .Format(item.Origin, item.Title, item.Caption, item.EditorialCaption, item.ContextTitle, item.ContextSubtitle)
            .EffectiveCaption;
        return new SearchPhotoTile(
            photo.Rank,
            "asset-" + item.Id.ToString(CultureInfo.InvariantCulture),
            addresses.GridThumbnail ?? addresses.Thumbnail,
            addresses.Display,
            addresses.Original,
            addresses.Download,
            addresses.Source,
            name,
            item.SourceLabel,
            TimeZoneInfo.ConvertTime(item.MediaDateUtc, TimeZoneHelper.GetIst()).ToString("d MMM yyyy", CultureInfo.InvariantCulture),
            string.Equals(caption, name, StringComparison.OrdinalIgnoreCase) ? null : caption,
            photo.Tagged);
    }
}
