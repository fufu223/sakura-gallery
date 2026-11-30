namespace PrismShelf.Features.SceneGallery;

/// <summary>描述画集中的一幅画片，以及可选的原片位置。</summary>
/// <param name="Key">宿主提供的稳定标识，收藏、手记与恢复均使用此值。</param>
/// <param name="Title">真实作品名；为空时视图展示图片文件名。</param>
/// <param name="ImageUri">本地绝对文件路径或应用资源 pack URI。</param>
/// <param name="Episode">宿主能解析的来源分集；本地图可为空。</param>
/// <param name="At">原片中的精确位置。零表示片头，空表示没有时间记录。</param>
public sealed record SceneItem(string Key, string Title, string ImageUri, string? Episode, TimeSpan? At)
{
    /// <summary>小说彩页所属的原章标识，宿主据此恢复阅读位置。</summary>
    public string? Chapter { get; init; }
}
