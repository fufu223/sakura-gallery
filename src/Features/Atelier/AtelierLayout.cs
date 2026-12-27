using System.Windows;

namespace PrismShelf.Atelier;

/// <summary>纵向画集流中的一项。每项高度在编排时确定，供虚拟化列表稳定滚动。</summary>
internal abstract class FlowItem
{
    public double Height { get; init; }
    public double Margin { get; init; }
    public Thickness SideMargin => new(Margin, 0, Margin, 0);
}

/// <summary>展厅顶部的浮层轮播舞台。</summary>
internal sealed class HeroFlowItem : FlowItem
{
    public required IReadOnlyList<AtelierFeatured> Slides { get; init; }
}

/// <summary>策展视觉主题横向卡片条。</summary>
internal sealed class ThemeStripItem : FlowItem
{
    public required IReadOnlyList<AtelierThemeCardModel> Cards { get; init; }
}

/// <summary>艺术墙顶部工具栏（模式切换与随机换展）。</summary>
internal sealed class WallToolbarItem : FlowItem
{
    public required string Title { get; init; }
    public required int Count { get; init; }
    public required bool CelMode { get; init; }
    public string BentoTag => CelMode ? "" : "active";
    public string CelTag => CelMode ? "active" : "";
    public string CountText => $"{Count} 幅";
}

/// <summary>典藏目录多列拼贴行。</summary>
internal sealed class CollectionRowItem : FlowItem
{
    public required IReadOnlyList<CollectionCardModel> Cards { get; init; }
    public required int Columns { get; init; }
}

/// <summary>灵感探索画师横向列表项。</summary>
internal sealed class ExploreArtistsItem : FlowItem
{
    public required IReadOnlyList<AtelierArtistChipModel> Artists { get; init; }
}

/// <summary>灵感探索画师条条目。</summary>
internal sealed record AtelierArtistChipModel(string Name, AtelierPiece Avatar, int Count, bool IsSelected)
{
    public string CountLabel => $"{Count} 幅";
    public string ActiveTag => IsSelected ? "active" : "";
}

/// <summary>灵感探索视觉标签云项，区分精选标签与次级标签。</summary>
internal sealed class ExploreTagsItem : FlowItem
{
    public required IReadOnlyList<AtelierTagChipModel> FeaturedTags { get; init; }
    public required IReadOnlyList<AtelierTagChipModel> SecondaryTags { get; init; }
    public required bool HasMoreTags { get; init; }
    public required bool ShowAllTags { get; init; }
    public string ToggleLabel => ShowAllTags ? "收起部分标签" : "展开全部标签";
    public Visibility ToggleVisibility => HasMoreTags || ShowAllTags ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SecondaryVisibility => SecondaryTags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>灵感探索标签条目。</summary>
internal sealed record AtelierTagChipModel(string Tag, string Label, int Count, bool IsSelected)
{
    public string Display => $"{Label}  {Count}";
    public string ActiveTag => IsSelected ? "active" : "";
    public string AutomationId => $"TagChip_{Tag}";
}

/// <summary>单张已排版的画片槽位。</summary>
internal sealed record TileSlot(
    AtelierPiece Piece,
    double Left,
    double Top,
    double Width,
    double Height,
    int Edge,
    bool Chamfered = false,
    string Badge = "");

/// <summary>承载一组绝对定位图块的虚拟化行。</summary>
internal sealed class TilesItem : FlowItem
{
    public required IReadOnlyList<TileSlot> Tiles { get; init; }
}

/// <summary>展开更多展品按钮行。</summary>
internal sealed class WallMoreItem : FlowItem
{
    public required string Label { get; init; }
}

/// <summary>典藏目录路由中的三联拼贴封面卡模型。</summary>
internal sealed class CollectionCardModel
{
    public required AtelierChapter Chapter { get; init; }
    public required AtelierPiece Lead { get; init; }
    public AtelierPiece? Sub1 { get; init; }
    public AtelierPiece? Sub2 { get; init; }
    public double CardWidth { get; init; } = 320;
    public string CountLabel => $"{Chapter.Pieces.Count} 幅";
}

/// <summary>等高行排版：每行缩放到正好填满宽度，最后一行不拉伸。</summary>
internal static class JustifiedLayout
{
    /// <summary>按宽高比切行。</summary>
    public static List<(int Start, int Count, double Height, bool Filled)> Rows(
        IReadOnlyList<double> aspects,
        double width,
        double target,
        double gap)
    {
        var rows = new List<(int, int, double, bool)>();
        int start = 0;
        double sum = 0;
        for (int i = 0; i < aspects.Count; i++)
        {
            sum += aspects[i];
            int count = i - start + 1;
            if (sum * target + gap * (count - 1) < width) continue;
            rows.Add((start, count, (width - gap * (count - 1)) / sum, true));
            start = i + 1;
            sum = 0;
        }

        if (start < aspects.Count)
        {
            int count = aspects.Count - start;
            rows.Add((start, count, Math.Min(target, (width - gap * (count - 1)) / sum), false));
        }

        return rows;
    }
}

/// <summary>将任意作品列表编排为交错艺术框墙或斜切透卡墙。</summary>
internal static class AtelierWallBuilder
{
    public const double Gap = 14;

    /// <summary>生成完整的艺术展墙行序列。</summary>
    public static List<FlowItem> BuildWall(
        IReadOnlyList<AtelierPiece> pieces,
        double inner,
        double margin,
        bool chamfered,
        int displayLimit)
    {
        if (pieces.Count == 0) return [];
        int count = Math.Min(pieces.Count, displayLimit);
        return BuildWallSlice(pieces, 0, count, inner, margin, chamfered, pieces.Count > count);
    }

    /// <summary>生成指定区间的展墙行序列，用于「继续展开更多」增量追加而不重置整表。</summary>
    public static List<FlowItem> BuildWallSlice(
        IReadOnlyList<AtelierPiece> pieces,
        int startIndex,
        int takeCount,
        double inner,
        double margin,
        bool chamfered,
        bool hasMore)
    {
        var items = new List<FlowItem>();
        if (startIndex >= pieces.Count || takeCount <= 0) return items;

        int end = Math.Min(pieces.Count, startIndex + takeCount);
        var shown = startIndex == 0 && end == pieces.Count
            ? pieces
            : pieces.Skip(startIndex).Take(end - startIndex).ToList();
        if (shown.Count < 4)
        {
            BuildSmall(shown, inner, margin, chamfered, items);
        }
        else
        {
            BuildBentoModules(shown, inner, margin, chamfered, items);
        }

        if (hasMore)
        {
            items.Add(new WallMoreItem
            {
                Height = 76,
                Margin = margin,
                Label = $"继续展开更多展品（已展 {end} / {pieces.Count} 幅）",
            });
        }

        return items;
    }

    private static void BuildSmall(
        IReadOnlyList<AtelierPiece> pieces,
        double inner,
        double margin,
        bool chamfered,
        List<FlowItem> items)
    {
        int index = 0;
        if (pieces.Count >= 3)
        {
            double leadW = Math.Round((inner - Gap) * 0.62);
            double sideW = inner - Gap - leadW;
            double leadH = Math.Clamp(Math.Round(leadW * 0.58), 260, 420);
            double sideH = (leadH - Gap) / 2;
            items.Add(new TilesItem
            {
                Height = leadH + Gap,
                Margin = margin,
                Tiles =
                [
                    new TileSlot(pieces[0], 0, 0, leadW, leadH, AtelierThumbs.TierFor(leadW, leadH), chamfered, BadgeOf(pieces[0])),
                    new TileSlot(pieces[1], leadW + Gap, 0, sideW, sideH, AtelierThumbs.TierFor(sideW, sideH), chamfered, BadgeOf(pieces[1])),
                    new TileSlot(pieces[2], leadW + Gap, sideH + Gap, sideW, sideH, AtelierThumbs.TierFor(sideW, sideH), chamfered, BadgeOf(pieces[2])),
                ],
            });
            index = 3;
        }

        if (index < pieces.Count)
        {
            var rest = pieces.Skip(index).ToList();
            var rows = JustifiedLayout.Rows(rest.Select(p => p.Aspect).ToList(), inner, 260, Gap);
            foreach (var row in rows) items.Add(BuildRow(rest, row, inner, margin, chamfered));
        }
    }

    private static void BuildBentoModules(
        IReadOnlyList<AtelierPiece> pieces,
        double inner,
        double margin,
        bool chamfered,
        List<FlowItem> items)
    {
        // 漫画分镜不规则拼贴：4 列网格，首格（及每 7 幅的周期焦点）跨 2 列 2 行。
        double rowH = Math.Clamp(Math.Round(inner * 0.145), 150, 190);
        double colW = Math.Round((inner - Gap * 3) / 4);
        int i = 0;

        while (i < pieces.Count)
        {
            int left = pieces.Count - i;
            if (left >= 7)
            {
                items.Add(ModuleManga(pieces, i, margin, colW, rowH, chamfered));
                i += 7;
            }
            else if (left >= 4)
            {
                items.Add(ModuleMangaFour(pieces, i, margin, colW, rowH, chamfered));
                i += 4;
            }
            else
            {
                var slice = pieces.Skip(i).ToList();
                var rows = JustifiedLayout.Rows(slice.Select(p => p.Aspect).ToList(), inner, Math.Clamp(rowH * 1.2, 180, 240), Gap);
                foreach (var row in rows) items.Add(BuildRow(slice, row, inner, margin, chamfered));
                i = pieces.Count;
            }
        }
    }

    private static TilesItem ModuleManga(
        IReadOnlyList<AtelierPiece> pieces,
        int start,
        double margin,
        double colW,
        double rowH,
        bool chamfered)
    {
        double w2 = colW * 2 + Gap;
        double x2 = w2 + Gap;
        double x3 = x2 + colW + Gap;
        double y1 = rowH + Gap;
        double y2 = (rowH + Gap) * 2;
        var quad = new[] { pieces[start], pieces[start + 1], pieces[start + 2], pieces[start + 3], pieces[start + 4], pieces[start + 5], pieces[start + 6] };

        double leadEdge = rowH * 2 + Gap;
        int tierSmall = AtelierThumbs.TierFor(colW, rowH);
        int tierWide = AtelierThumbs.TierFor(w2, rowH);
        int tierLead = AtelierThumbs.TierFor(w2, leadEdge);
        return new TilesItem
        {
            Height = rowH * 3 + Gap * 3,
            Margin = margin,
            Tiles =
            [
                new TileSlot(quad[0], 0, 0, w2, leadEdge, tierLead, chamfered, BadgeOf(quad[0])),
                new TileSlot(quad[1], x2, 0, colW, rowH, tierSmall, chamfered, BadgeOf(quad[1])),
                new TileSlot(quad[2], x3, 0, colW, rowH, tierSmall, chamfered, BadgeOf(quad[2])),
                new TileSlot(quad[3], x2, y1, w2, rowH, tierWide, chamfered, BadgeOf(quad[3])),
                new TileSlot(quad[4], 0, y2, colW, rowH, tierSmall, chamfered, BadgeOf(quad[4])),
                new TileSlot(quad[5], colW + Gap, y2, w2, rowH, tierWide, chamfered, BadgeOf(quad[5])),
                new TileSlot(quad[6], x3, y2, colW, rowH, tierSmall, chamfered, BadgeOf(quad[6])),
            ],
        };
    }

    private static TilesItem ModuleMangaFour(
        IReadOnlyList<AtelierPiece> pieces,
        int start,
        double margin,
        double colW,
        double rowH,
        bool chamfered)
    {
        double w2 = colW * 2 + Gap;
        double x2 = w2 + Gap;
        double x3 = x2 + colW + Gap;
        double y1 = rowH + Gap;
        var quad = new[] { pieces[start], pieces[start + 1], pieces[start + 2], pieces[start + 3] };

        double leadEdge = rowH * 2 + Gap;
        int tierSmall = AtelierThumbs.TierFor(colW, rowH);
        int tierWide = AtelierThumbs.TierFor(w2, rowH);
        int tierLead = AtelierThumbs.TierFor(w2, leadEdge);
        return new TilesItem
        {
            Height = rowH * 2 + Gap * 2,
            Margin = margin,
            Tiles =
            [
                new TileSlot(quad[0], 0, 0, w2, leadEdge, tierLead, chamfered, BadgeOf(quad[0])),
                new TileSlot(quad[1], x2, 0, colW, rowH, tierSmall, chamfered, BadgeOf(quad[1])),
                new TileSlot(quad[2], x3, 0, colW, rowH, tierSmall, chamfered, BadgeOf(quad[2])),
                new TileSlot(quad[3], x2, y1, w2, rowH, tierWide, chamfered, BadgeOf(quad[3])),
            ],
        };
    }

    private static TilesItem BuildRow(
        IReadOnlyList<AtelierPiece> pieces,
        (int Start, int Count, double Height, bool Filled) row,
        double inner,
        double margin,
        bool chamfered)
    {
        var tiles = new List<TileSlot>();
        double left = 0;
        double height = Math.Round(row.Height);
        for (int i = 0; i < row.Count; i++)
        {
            var piece = pieces[row.Start + i];
            double width = Math.Round(piece.Aspect * row.Height);
            if (row.Filled && i == row.Count - 1) width = Math.Max(1, inner - left);
            int edge = AtelierThumbs.TierFor(width, height);
            tiles.Add(new TileSlot(piece, left, 0, width, height, edge, chamfered, BadgeOf(piece)));
            left += width + Gap;
        }

        return new TilesItem { Height = height + Gap, Margin = margin, Tiles = tiles };
    }

    private static string BadgeOf(AtelierPiece piece) =>
        piece.Group.StartsWith("\u0000", StringComparison.Ordinal)
            ? ""
            : AtelierCatalog.Describe(piece.Group).Title;
}
