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
    public const double Gap = 12;

    /// <summary>生成完整的艺术展墙行序列。</summary>
    public static List<FlowItem> BuildWall(
        IReadOnlyList<AtelierPiece> pieces,
        double inner,
        double margin,
        bool chamfered,
        int displayLimit)
    {
        var items = new List<FlowItem>();
        if (pieces.Count == 0) return items;

        var shown = pieces.Count > displayLimit ? pieces.Take(displayLimit).ToList() : pieces;
        if (shown.Count < 6)
        {
            BuildSmall(shown, inner, margin, chamfered, items);
        }
        else
        {
            BuildBentoModules(shown, inner, margin, chamfered, items);
        }

        if (pieces.Count > displayLimit)
        {
            items.Add(new WallMoreItem
            {
                Height = 76,
                Margin = margin,
                Label = $"继续展开更多展品（已展 {shown.Count} / {pieces.Count} 幅）",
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
                    new TileSlot(pieces[0], 0, 0, leadW, leadH, AtelierThumbs.Large, chamfered, BadgeOf(pieces[0])),
                    new TileSlot(pieces[1], leadW + Gap, 0, sideW, sideH, AtelierThumbs.Small, chamfered, BadgeOf(pieces[1])),
                    new TileSlot(pieces[2], leadW + Gap, sideH + Gap, sideW, sideH, AtelierThumbs.Small, chamfered, BadgeOf(pieces[2])),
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
        double unitH = Math.Clamp(Math.Round(inner * 0.36), 340, 450);
        double rowTarget = Math.Clamp(Math.Round(inner / 4.8), 185, 250);
        int i = 0;
        int phase = 0;

        while (i < pieces.Count)
        {
            int left = pieces.Count - i;
            if (phase % 2 == 0 && left >= 4)
            {
                if (phase % 4 == 0)
                {
                    items.Add(ModuleSpotlightLeft(pieces, i, inner, margin, unitH, chamfered));
                }
                else
                {
                    items.Add(ModuleTriptychRightTall(pieces, i, inner, margin, unitH, chamfered));
                }

                i += 4;
            }
            else
            {
                int take = Math.Min(left, phase % 3 == 1 ? 4 : 3);
                var slice = pieces.Skip(i).Take(take).ToList();
                var rows = JustifiedLayout.Rows(slice.Select(p => p.Aspect).ToList(), inner, rowTarget, Gap);
                foreach (var row in rows) items.Add(BuildRow(slice, row, inner, margin, chamfered));
                i += take;
            }

            phase++;
        }
    }

    private static TilesItem ModuleSpotlightLeft(
        IReadOnlyList<AtelierPiece> pieces,
        int start,
        double inner,
        double margin,
        double height,
        bool chamfered)
    {
        double wLead = Math.Round((inner - Gap) * 0.56);
        double wRight = inner - Gap - wLead;
        double hTop = Math.Round((height - Gap) * 0.47);
        double hBot = height - Gap - hTop;
        double wSub1 = Math.Round((wRight - Gap) * 0.5);
        double wSub2 = wRight - Gap - wSub1;

        var p0 = pieces[start];
        var p1 = pieces[start + 1];
        var p2 = pieces[start + 2];
        var p3 = pieces[start + 3];

        return new TilesItem
        {
            Height = height + Gap,
            Margin = margin,
            Tiles =
            [
                new TileSlot(p0, 0, 0, wLead, height, AtelierThumbs.Large, chamfered, BadgeOf(p0)),
                new TileSlot(p1, wLead + Gap, 0, wSub1, hTop, AtelierThumbs.Small, chamfered, BadgeOf(p1)),
                new TileSlot(p2, wLead + Gap + wSub1 + Gap, 0, wSub2, hTop, AtelierThumbs.Small, chamfered, BadgeOf(p2)),
                new TileSlot(p3, wLead + Gap, hTop + Gap, wRight, hBot, AtelierThumbs.Large, chamfered, BadgeOf(p3)),
            ],
        };
    }

    private static TilesItem ModuleTriptychRightTall(
        IReadOnlyList<AtelierPiece> pieces,
        int start,
        double inner,
        double margin,
        double height,
        bool chamfered)
    {
        double wLeft = Math.Round((inner - Gap) * 0.66);
        double wTall = inner - Gap - wLeft;
        double hTop = Math.Round((height - Gap) * 0.46);
        double hBot = height - Gap - hTop;
        double wL1 = Math.Round((wLeft - Gap) * 0.5);
        double wL2 = wLeft - Gap - wL1;

        var quad = new[] { pieces[start], pieces[start + 1], pieces[start + 2], pieces[start + 3] };
        // 最窄长（宽高比最小）的作品放入右侧竖幅高框，减少裁剪。
        int tallIdx = 3;
        double minAspect = quad[3].Aspect;
        for (int k = 0; k < 3; k++)
        {
            if (quad[k].Aspect < minAspect)
            {
                minAspect = quad[k].Aspect;
                tallIdx = k;
            }
        }

        if (tallIdx != 3) (quad[3], quad[tallIdx]) = (quad[tallIdx], quad[3]);

        return new TilesItem
        {
            Height = height + Gap,
            Margin = margin,
            Tiles =
            [
                new TileSlot(quad[0], 0, 0, wL1, hTop, AtelierThumbs.Small, chamfered, BadgeOf(quad[0])),
                new TileSlot(quad[1], wL1 + Gap, 0, wL2, hTop, AtelierThumbs.Small, chamfered, BadgeOf(quad[1])),
                new TileSlot(quad[2], 0, hTop + Gap, wLeft, hBot, AtelierThumbs.Large, chamfered, BadgeOf(quad[2])),
                new TileSlot(quad[3], wLeft + Gap, 0, wTall, height, AtelierThumbs.Large, chamfered, BadgeOf(quad[3])),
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
            int edge = height > 320 || width > 560 ? AtelierThumbs.Large : AtelierThumbs.Small;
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
