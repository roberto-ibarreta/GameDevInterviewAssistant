using InterviewAssistant.Core.Models;
using InterviewAssistant.Language;

namespace UnitTests;

/// <summary>
/// Regression corpus of technical Mandarin vocabulary used in game-development interviews. Readings
/// follow standard Putonghua dictionaries (现代汉语词典); each must render exactly, with no uncertainty
/// marker, in every Pinyin format.
/// </summary>
public class TechnicalPinyinTests
{
    private static readonly PinyinService Service = new();

    public static TheoryData<string, string> Terms => new()
    {
        { "网络延迟", "wǎng luò yán chí" },
        { "客户端预测", "kè hù duān yù cè" },
        { "服务器权威", "fú wù qì quán wēi" },
        { "状态同步", "zhuàng tài tóng bù" },
        { "插值", "chā zhí" },
        { "外推", "wài tuī" },
        { "回调", "huí diào" },
        { "多线程", "duō xiàn chéng" },
        { "异步编程", "yì bù biān chéng" },
        { "垃圾回收", "lā jī huí shōu" },
        { "内存分配", "nèi cún fēn pèi" },
        { "对象池", "duì xiàng chí" },
        { "序列化", "xù liè huà" },
        { "反序列化", "fǎn xù liè huà" },
        { "渲染管线", "xuàn rǎn guǎn xiàn" },
        { "物理引擎", "wù lǐ yǐn qíng" },
        { "帧同步", "zhēn tóng bù" },
        { "数据包", "shù jù bāo" },
        { "丢包", "diū bāo" },
        { "带宽", "dài kuān" },
        { "延迟补偿", "yán chí bǔ cháng" },
        { "碰撞检测", "pèng zhuàng jiǎn cè" },
        { "协程", "xié chéng" },
        { "泛型", "fàn xíng" },
        { "委托", "wěi tuō" },
        { "依赖注入", "yī lài zhù rù" },
        { "单例模式", "dān lì mó shì" },
        { "观察者模式", "guān chá zhě mó shì" },
        { "场景树", "chǎng jǐng shù" },
        { "节点", "jié diǎn" },
        { "信号", "xìn hào" },
        { "主机迁移", "zhǔ jī qiān yí" },
        { "匹配", "pǐ pèi" },
        { "快照", "kuài zhào" },
        { "权威服务器", "quán wēi fú wù qì" },
        { "性能分析", "xìng néng fēn xī" },
        { "内存泄漏", "nèi cún xiè lòu" },
        { "卡顿", "kǎ dùn" },
        { "掉帧", "diào zhēn" },
        { "合批", "hé pī" },
        { "线程安全", "xiàn chéng ān quán" },
        { "死锁", "sǐ suǒ" },
        { "竞态条件", "jìng tài tiáo jiàn" },
        { "重新同步", "chóng xīn tóng bù" },
        { "调度器", "diào dù qì" },
        { "着色器", "zhuó sè qì" },
        { "压缩", "yā suō" },
        { "量化", "liàng huà" },
        { "向量", "xiàng liàng" },
        { "增量更新", "zēng liàng gēng xīn" },
        { "测量延迟", "cè liáng yán chí" },
        { "衡量", "héng liáng" },
        { "预测回滚", "yù cè huí gǔn" },
        { "专用服务器", "zhuān yòng fú wù qì" },
    };

    [Theory]
    [MemberData(nameof(Terms))]
    public void Technical_term_has_the_dictionary_reading(string term, string expected)
    {
        var result = Service.Convert(term);
        Assert.Equal(expected, Service.Render(result, PinyinFormat.ToneMarks));
        Assert.DoesNotContain(result.Tokens, t => t.IsUncertain);
    }

    [Fact]
    public void Terms_inside_mixed_sentences_keep_english_words_and_readings()
    {
        var r = Service.Render(Service.Convert("我会用 RPC 做状态同步，客户端预测可以减少网络延迟。"), PinyinFormat.ToneMarks);
        Assert.Contains("RPC", r);
        Assert.Contains("zhuàng tài tóng bù", r);
        Assert.Contains("kè hù duān yù cè", r);
        Assert.Contains("wǎng luò yán chí", r);
    }

    [Theory]
    [InlineData("多线程", PinyinFormat.ToneNumbers, "duo1 xian4 cheng2")]
    [InlineData("多线程", PinyinFormat.NoTones, "duo xian cheng")]
    [InlineData("渲染管线", PinyinFormat.ToneNumbers, "xuan4 ran3 guan3 xian4")]
    public void Other_formats_render_the_same_readings(string term, PinyinFormat format, string expected) =>
        Assert.Equal(expected, Service.Render(Service.Convert(term), format));
}
