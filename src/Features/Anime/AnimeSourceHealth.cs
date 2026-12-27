using System.Runtime.CompilerServices;

namespace PrismShelf.Features.Anime;

/// <summary>按源实例记录当前网络下的业务解析结果，源被移除后不再保留其失败记录。</summary>
internal sealed class AnimeSourceHealth
{
    private static readonly ConditionalWeakTable<AnimeRuleSource, AnimeSourceHealth> states = new();
    private int version = AnimeNetwork.Version;
    private int failures;
    private long retryAt;
    private bool verified;
    private (string Title, int Episode)? sample;

    private static AnimeSourceHealth For(AnimeRuleSource source) => states.GetValue(source, static _ => new());

    /// <summary>判断源是否仍在临时降级期内，网络变更或冷却结束后重新参与正常竞速。</summary>
    internal static bool IsDegraded(AnimeRuleSource source)
    {
        var state = For(source);
        lock (state)
        {
            state.Refresh(source);
            return state.retryAt != 0;
        }
    }

    /// <summary>只复用当前网络下该源自身命中过的单集，不持久化或向其他源分享检索记录。</summary>
    internal static (string Title, int Episode)? GetSample(AnimeRuleSource source)
    {
        var state = For(source);
        lock (state)
        {
            state.Refresh(source);
            return state.sample;
        }
    }

    /// <summary>登记当前网络的业务结果。正数是毫秒耗时，零表示样本未命中，负数表示请求或解析失败。</summary>
    internal static void Record(AnimeRuleSource source, int networkVersion, int latencyMs,
        (string Title, int Episode)? sample = null)
    {
        var state = For(source);
        lock (state)
        {
            state.Refresh(source);
            if (networkVersion != state.version)
            {
                return;
            }
            source.LatencyMs = latencyMs;
            state.verified = latencyMs > 0;
            // 未收录不等于故障，也不能据此证明可播；下次测速换回默认样本。
            if (latencyMs >= 0) state.sample = sample;
            state.failures = latencyMs < 0 ? state.failures + 1 : 0;
            // 不写入 Enabled。连续两次失败后推迟参与竞速，期间任何一次成功都立即恢复。
            state.retryAt = state.failures >= 2 ? Environment.TickCount64 + 120_000 : 0;
        }
    }

    private void Refresh(AnimeRuleSource source)
    {
        int current = AnimeNetwork.Version;
        if (version != current || (retryAt != 0 && Environment.TickCount64 >= retryAt))
        {
            if (version != current) sample = null;
            version = current;
            verified = false;
            failures = 0;
            retryAt = 0;
            source.LatencyMs = 0;
        }
    }

    /// <summary>汇总当前网络的可用、待测和异常源数量；存档中的历史延迟不作为本次在线证明。</summary>
    internal static string Describe(IReadOnlyList<AnimeRuleSource> sources)
    {
        int enabled = 0;
        int available = 0;
        int degraded = 0;
        int failed = 0;
        foreach (var source in sources)
        {
            var state = For(source);
            lock (state)
            {
                state.Refresh(source);
                if (!source.Enabled) continue;
                enabled++;
                if (state.verified) available++;
                else if (state.retryAt != 0) degraded++;
                else if (state.failures > 0) failed++;
            }
        }
        if (enabled == 0) return sources.Count == 0 ? "未接源站" : "未启用源站";
        int pending = enabled - available - failed - degraded;
        string status = $"{available}/{enabled} 源可用";
        if (pending > 0) status += $" · {pending} 待测";
        if (failed > 0) status += $" · {failed} 异常";
        if (degraded > 0) status += $" · {degraded} 降级";
        return status;
    }
}
