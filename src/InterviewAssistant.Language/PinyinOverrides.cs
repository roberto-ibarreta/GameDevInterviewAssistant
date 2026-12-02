namespace InterviewAssistant.Language;

/// <summary>
/// Application phrase dictionary applied before the library (longest match wins). Corrects known
/// library mistakes (e.g. 服务器重新 → library reads 重 as zhòng via the overlapping word 器重),
/// covers game-development vocabulary, and confirms common default readings of ambiguous characters.
/// Values are space-separated, lower-case, tone-marked syllables; one per character.
/// </summary>
public static class PinyinOverrides
{
    public static readonly IReadOnlyDictionary<string, string> Phrases = new Dictionary<string, string>
    {
        // 重 chóng (again) vs zhòng (heavy/important)
        ["重新"] = "chóng xīn", ["重复"] = "chóng fù", ["重做"] = "chóng zuò", ["重启"] = "chóng qǐ",
        ["重连"] = "chóng lián", ["重试"] = "chóng shì", ["重构"] = "chóng gòu", ["重载"] = "chóng zài",
        ["重写"] = "chóng xiě", ["重置"] = "chóng zhì", ["重放"] = "chóng fàng", ["重建"] = "chóng jiàn",
        ["重传"] = "chóng chuán", ["重入"] = "chóng rù", ["重叠"] = "chóng dié", ["重演"] = "chóng yǎn",
        ["重要"] = "zhòng yào", ["重力"] = "zhòng lì", ["重点"] = "zhòng diǎn", ["重视"] = "zhòng shì",
        // 数 shǔ (count) vs shù (number)
        ["数一数"] = "shǔ yī shǔ", ["数据"] = "shù jù", ["数组"] = "shù zǔ", ["数量"] = "shù liàng",
        ["数值"] = "shù zhí", ["数学"] = "shù xué", ["参数"] = "cān shù", ["函数"] = "hán shù",
        ["帧数"] = "zhēn shù", ["次数"] = "cì shù", ["个数"] = "gè shù", ["数据库"] = "shù jù kù",
        // 行 háng (line/row) vs xíng (go/do)
        ["行代码"] = "háng dài mǎ", ["每行"] = "měi háng", ["多行"] = "duō háng", ["单行"] = "dān háng",
        ["行号"] = "háng hào", ["银行"] = "yín háng", ["行业"] = "háng yè", ["执行"] = "zhí xíng",
        ["运行"] = "yùn xíng", ["并行"] = "bìng xíng", ["进行"] = "jìn xíng", ["行为"] = "xíng wéi",
        ["行为树"] = "xíng wéi shù", ["可行"] = "kě xíng", ["运行时"] = "yùn xíng shí",
        // 调 diào vs tiáo
        ["调用"] = "diào yòng", ["调试"] = "tiáo shì", ["调度"] = "diào dù", ["调整"] = "tiáo zhěng",
        ["调优"] = "tiáo yōu", ["回调"] = "huí diào", ["协调"] = "xié tiáo", ["调用栈"] = "diào yòng zhàn",
        // 长 cháng vs zhǎng
        ["长度"] = "cháng dù", ["长连接"] = "cháng lián jiē", ["增长"] = "zēng zhǎng", ["成长"] = "chéng zhǎng",
        // 还 hái vs huán
        ["还在"] = "hái zài", ["还没"] = "hái méi", ["还有"] = "hái yǒu", ["还要"] = "hái yào",
        ["还会"] = "hái huì", ["还可以"] = "hái kě yǐ", ["还能"] = "hái néng", ["还是"] = "hái shì",
        ["还需要"] = "hái xū yào",
        // 传 chuán vs zhuàn
        ["传输"] = "chuán shū", ["传递"] = "chuán dì", ["传参"] = "chuán cān", ["传给"] = "chuán gěi",
        // 差 chā / chà / chāi
        ["差值"] = "chā zhí", ["误差"] = "wù chā", ["时间差"] = "shí jiān chā", ["差异"] = "chā yì",
        ["差别"] = "chā bié", ["差不多"] = "chà bù duō",
        // misc ambiguous characters in technical speech
        ["处理"] = "chǔ lǐ", ["处理器"] = "chǔ lǐ qì", ["好处"] = "hǎo chù", ["觉得"] = "jué de",
        ["种类"] = "zhǒng lèi", ["角色"] = "jué sè", ["视角"] = "shì jiǎo", ["角度"] = "jiǎo dù",
        ["帧率"] = "zhēn lǜ", ["频率"] = "pín lǜ", ["效率"] = "xiào lǜ", ["概率"] = "gài lǜ",
        ["码率"] = "mǎ lǜ", ["相机"] = "xiàng jī", ["相同"] = "xiāng tóng", ["空间"] = "kōng jiān",
        ["空闲"] = "kòng xián", ["弹性"] = "tán xìng", ["子弹"] = "zǐ dàn", ["着色器"] = "zhuó sè qì",
        ["降低"] = "jiàng dī", ["少量"] = "shǎo liàng", ["应该"] = "yīng gāi", ["响应"] = "xiǎng yìng",
        ["模型"] = "mó xíng", ["模块"] = "mó kuài", ["模板"] = "mú bǎn", ["模式"] = "mó shì",
        ["变量"] = "biàn liàng", ["更新"] = "gēng xīn", ["方便"] = "fāng biàn", ["便于"] = "biàn yú",
        ["冲突"] = "chōng tū", ["假设"] = "jiǎ shè", ["朝向"] = "cháo xiàng", ["曾经"] = "céng jīng",
        ["背包"] = "bēi bāo", ["背景"] = "bèi jǐng", ["曲线"] = "qū xiàn", ["散列"] = "sǎn liè",
        ["服务器"] = "fú wù qì", ["同步"] = "tóng bù", ["结构"] = "jié gòu", ["结果"] = "jié guǒ",
        // 量 liàng (quantity) vs liáng (to measure). Library read 量化 as liáng with uncertainty (2026-12-02).
        ["量化"] = "liàng huà", ["向量"] = "xiàng liàng", ["增量"] = "zēng liàng", ["流量"] = "liú liàng",
        ["容量"] = "róng liàng", ["常量"] = "cháng liàng", ["质量"] = "zhì liàng", ["分量"] = "fèn liàng",
        ["测量"] = "cè liáng", ["衡量"] = "héng liáng", ["估量"] = "gū liáng", ["量一下"] = "liáng yī xià",
        // Core interview vocabulary (verified correct; pinned so a library upgrade cannot change them).
        ["网络延迟"] = "wǎng luò yán chí", ["客户端预测"] = "kè hù duān yù cè", ["服务器权威"] = "fú wù qì quán wēi",
        ["状态同步"] = "zhuàng tài tóng bù", ["插值"] = "chā zhí", ["外推"] = "wài tuī", ["多线程"] = "duō xiàn chéng",
        ["异步编程"] = "yì bù biān chéng", ["垃圾回收"] = "lā jī huí shōu", ["内存分配"] = "nèi cún fēn pèi",
        ["对象池"] = "duì xiàng chí", ["序列化"] = "xù liè huà", ["反序列化"] = "fǎn xù liè huà",
        ["渲染管线"] = "xuàn rǎn guǎn xiàn", ["物理引擎"] = "wù lǐ yǐn qíng", ["帧同步"] = "zhēn tóng bù",
        ["卡顿"] = "kǎ dùn", ["竞态条件"] = "jìng tài tiáo jiàn", ["预测回滚"] = "yù cè huí gǔn",
        // Library errors found by probing common words (2026-12-02)
        ["为什么"] = "wèi shén me", ["还钱"] = "huán qián", ["归还"] = "guī huán",
        // 都 is read dōu by default (see CharacterDefaults); these are the dū exceptions.
        ["首都"] = "shǒu dū", ["成都"] = "chéng dū", ["都市"] = "dū shì", ["京都"] = "jīng dū",
        ["古都"] = "gǔ dū", ["都城"] = "dū chéng", ["国都"] = "guó dū",
    };

    /// <summary>
    /// Characters whose library reading (including library phrase entries such as 都是 → dū shì) is
    /// wrong far more often than right. Applied unless an override phrase covers the character.
    /// </summary>
    public static readonly IReadOnlyDictionary<char, string> CharacterDefaults = new Dictionary<char, string>
    {
        ['都'] = "dōu",
    };

    public static int MaxPhraseLength { get; } = Phrases.Keys.Max(k => k.Length);
}
