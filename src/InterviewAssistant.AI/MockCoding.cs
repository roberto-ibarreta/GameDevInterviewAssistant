using System.Text;
using InterviewAssistant.Core.Coding;

namespace InterviewAssistant.AI;

/// <summary>
/// Offline Live Coding demo for the Mock provider: a fixed talk track and solution in the requested language
/// (it does not read the screenshots). Clearly labelled as mock output.
/// </summary>
internal static class MockCoding
{
    private static readonly (string En, string Zh)[] TalkTrack =
    [
        ("[Clarify] So I need to find two entries that add up to the target and return their indices.", "[Clarify] 题目是要找到两个加起来等于目标值的元素，并返回它们的下标。"),
        ("I'll assume there's exactly one answer and I can't use the same element twice.", "我先假设只有一个答案，而且同一个元素不能用两次。"),
        ("[Idea] The simplest idea is to check every pair, which is O(n squared).", "[Idea] 最简单的做法是检查每一对，复杂度是 O(n²)。"),
        ("[Approach] Instead, I'll store each value's index in a hash map and look up the complement as I go.", "[Approach] 更好的做法是用哈希表记录每个值的下标，遍历时查找差值。"),
        ("[Code] I loop once, compute target minus the current value, and return as soon as the map has it.", "[Code] 我只遍历一次，算出目标值减去当前值，如果哈希表里有就直接返回。"),
        ("[Complexity] That's O(n) time and O(n) extra space.", "[Complexity] 时间复杂度 O(n)，额外空间 O(n)。"),
        ("[Tests] I'd test duplicates, negative numbers and the case with no answer.", "[Tests] 我会测试重复值、负数，以及没有答案的情况。"),
        ("This is mock-provider output; configure a real AI provider to solve the task on your screen.", "这是模拟服务的输出；配置真实的 AI 服务后才会解答屏幕上的题目。"),
    ];

    private static readonly Dictionary<string, string> Code = new()
    {
        ["csharp"] = """
            // Returns the indices of the two values that add up to target, or null.
            public static (int, int)? TwoSum(int[] values, int target)
            {
                var seen = new Dictionary<int, int>();
                for (var i = 0; i < values.Length; i++)
                {
                    if (seen.TryGetValue(target - values[i], out var j)) return (j, i);
                    seen[values[i]] = i;
                }
                return null;
            }
            """,
        ["cpp"] = """
            // Returns the indices of the two values that add up to target, or nullopt.
            std::optional<std::pair<int, int>> TwoSum(const std::vector<int>& values, int target)
            {
                std::unordered_map<int, int> seen;
                for (int i = 0; i < static_cast<int>(values.size()); ++i)
                {
                    if (auto it = seen.find(target - values[i]); it != seen.end()) return std::make_pair(it->second, i);
                    seen[values[i]] = i;
                }
                return std::nullopt;
            }
            """,
        ["python"] = """
            # Returns the indices of the two values that add up to target, or None.
            def two_sum(values: list[int], target: int) -> tuple[int, int] | None:
                seen: dict[int, int] = {}
                for i, value in enumerate(values):
                    if target - value in seen:
                        return seen[target - value], i
                    seen[value] = i
                return None
            """,
        ["gdscript"] = """
            # Returns the indices of the two values that add up to target, or an empty array.
            func two_sum(values: Array[int], target: int) -> Array[int]:
                var seen := {}
                for i in values.size():
                    var need := target - values[i]
                    if seen.has(need):
                        return [seen[need], i]
                    seen[values[i]] = i
                return []
            """,
        ["hlsl"] = """
            // Mock example (HLSL has no hash maps): converts a texture to grayscale.
            Texture2D SourceTexture : register(t0);
            SamplerState LinearSampler : register(s0);

            float4 GrayscalePS(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target
            {
                float4 color = SourceTexture.Sample(LinearSampler, uv);
                float luminance = dot(color.rgb, float3(0.2126, 0.7152, 0.0722));
                return float4(luminance.xxx, color.a);
            }
            """,
    };

    public static string Respond(string systemPrompt, IReadOnlyList<string> langs)
    {
        var tag = "csharp";
        var at = systemPrompt.IndexOf(CodingProtocol.LanguageMarker, StringComparison.Ordinal);
        if (at >= 0)
        {
            var end = systemPrompt.IndexOf('\n', at);
            var value = systemPrompt[(at + CodingProtocol.LanguageMarker.Length)..(end < 0 ? systemPrompt.Length : end)].Trim();
            if (Code.ContainsKey(value)) tag = value;
        }

        var sb = new StringBuilder();
        for (var n = 0; n < TalkTrack.Length; n++)
            foreach (var lang in langs)
                sb.Append("A|").Append(lang).Append('|').Append(n + 1).Append(": ").Append(lang == "ZH" ? TalkTrack[n].Zh : TalkTrack[n].En).Append('\n');
        sb.Append("CODE|").Append(tag).Append('\n');
        sb.Append(Code[tag].Replace("\r\n", "\n")).Append('\n');
        sb.Append("END_CODE\n");
        sb.Append("C|").Append(langs[0]).Append("|1: ").Append(langs[0] == "ZH" ? "哈希表查找平均 O(1)。" : "Hash map lookups are O(1) on average.").Append('\n');
        return sb.ToString();
    }
}
