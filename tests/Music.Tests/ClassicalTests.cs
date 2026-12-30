using System.Text.RegularExpressions;
using Music.Core.Classical;

namespace Music.Tests;

/// <summary>클래식 안내 자료와, 곡을 작품에 잇는 규칙. 제목은 실제 음반에서 쓰는 표기를 본떴다.</summary>
public sealed class ClassicalTests
{
    static readonly Matcher matcher = new(Guide.Default);

    static string Find(string title, string album = "", string? artist = null, string? composer = null, string folder = "음악") =>
        matcher.Find(title, artist, album, null, $@"E:\음악\{folder}\01.flac", composer) is { } m ? m.Work?.Id ?? m.Composer.Key : "";

    [Theory]
    [InlineData("Sinfonie Nr.9 D-Moll OP.125", " symphony 9 d moll op125 ")]
    [InlineData("교향곡 제5번 '운명'", " symphony 5 운명 ")]
    [InlineData("交響曲　第7番より第1樂章", " symphony 7 より第1樂章 ")]
    [InlineData("Dvořák: Klavierkonzert, Opus 33", " dvorak pianoconcerto op33 ")]
    [InlineData("Eine kleine Nachtmusik, KV 525", " eine kleine nachtmusik k525 ")]
    public void 여러_표기를_한_모양으로_바꾼다(string text, string expected) => Assert.Equal(expected, Words.Normalize(text));

    [Theory]
    [InlineData("Beethoven: Symphony No. 5 in C Minor, Op. 67 - I. Allegro con brio", "beethoven/symphony-no-5")]
    [InlineData("Beethoven / Piano Conc No 5 in E flat maj 'Emperor'", "beethoven/piano-concerto-no-5")]
    [InlineData("[노다메 칸타빌레] Beethoven - 교향곡 제7번 1악장", "beethoven/symphony-no-7")]
    [InlineData("바이올린소나타5번 봄 2악장", "beethoven/violin-sonata-no-5", "no title", "베토벤")]
    [InlineData("Violin Concerto in D Major, Op. 77: I. Allegro non troppo", "brahms/violin-concerto", "Brahms & Stravinsky: Violin Concertos")]
    [InlineData("Rachmaninoff: Rhapsody on a Theme of Paganini, Op. 43", "rachmaninoff/rhapsody-on-a-theme-of-paganini")]
    [InlineData("Brahms: Variationen über ein Thema von Joseph Haydn, op. 56b", "brahms/variations-on-a-theme-by-haydn")]
    public void 제목에_적힌_작품을_찾는다(string title, string work, string album = "", string? artist = null) => Assert.Equal(work, Find(title, album, artist));

    [Theory]
    [InlineData("Magnificat en sol mineur, RV 610: X. Sicut erat", "Bach - Vivaldi: Magnificat & Concerti", "vivaldi")]
    [InlineData("Magnificat en sol mineur, RV 610: IX. Gloria Patri", "Bach - Vivaldi: Magnificat & Concerti", "vivaldi")]
    [InlineData("Concerto en Ré majeur Op. 3, No. 9, RV 230: II. Larghetto", "Vivaldi: Juditha Triumphans, RV 644", "vivaldi/l-estro-armonico")]
    [InlineData("6 Preludes & Fugues by J.S. Bach, S. 462: No. 1, Prelude in A Minor, BWV 543", "Liszt: Piano Works", "liszt")]
    [InlineData("Music for the Royal Fireworks, HWV 351: II. Allegro", "Royal Fireworks", "handel/music-for-the-royal-fireworks")]
    [InlineData("Magnificat en ré majeur, BWV 243: IX. Esurientes", "Bach - Vivaldi: Magnificat & Concerti", "bach/magnificat")]
    [InlineData("Piano Sonata in C Major, Hob. XVI:48 : II. Rondo", "Haydn, Liszt and Rachmaninoff - Piano Music", "haydn")]
    [InlineData("Violin Concerto in E Minor, Op. 64, MWV O14: II. Andante", "Mendelssohn & Shostakovich: Violin Concertos", "mendelssohn/violin-concerto")]
    public void 작품_번호의_약호로_작곡가를_가린다(string title, string album, string expected) => Assert.Equal(expected, Find(title, album));

    [Theory]
    [InlineData("1 Allegro con brio", "Beethoven - Symphony 5 in C minor Opus 67", "beethoven/symphony-no-5")]
    [InlineData("Allegro energico", "Symphonie Op 98", "brahms/symphony-no-4", "Brahms, Johannes")]
    [InlineData("Johann Sebastian Bach / Suite No.1 G-Dur 1. Prelude", "Johann Sebastian Bach 6 Cello-Suiten", "bach/cello-suites")]
    public void 악장_이름뿐이면_앨범에서_찾는다(string title, string album, string work, string? artist = null) => Assert.Equal(work, Find(title, album, artist));

    [Theory]
    // 별명이 같은 다른 작품
    [InlineData("Beethoven: Piano Sonata No. 15 in D Major, Op. 28 \"Pastorale\"", "", "beethoven/piano-sonatas")]
    // 이름만 딴 다른 음악
    [InlineData("Beethoven's 5 Secrets", "The Piano Guys", "")]
    [InlineData("Vivaldi's Song", "Love Songs", "")]
    [InlineData("I Like Chopin", "Gazebo", "")]
    [InlineData("봄", "브람스를 좋아하세요?", "")]
    // 목록에 없는 작곡가
    [InlineData("Duruflé: Requiem - Pie Jesu", "Fauré & Duruflé: Requiem", "")]
    [InlineData("Higdon: Violin Concerto - 1726", "Higdon & Tchaikovsky: Violin Concertos", "")]
    // 누구의 것인지 알 수 없는 제목
    [InlineData("Violin Concerto in D: I. Toccata", "Brahms & Stravinsky: Violin Concertos", "")]
    // 목록에 없는 작품은 작곡가까지만
    [InlineData("Prokofiev- Piano Concerto No. 2 in G Minor, Op. 16", "Rachmaninoff- Piano Concerto No. 3", "prokofiev")]
    [InlineData("Debussy: En blanc et noir, L.134 - 1. Avec emportement", "Debussy: Préludes II", "debussy")]
    // 앨범에 함께 실린 다른 작품
    [InlineData("Bruckner: Locus Iste (Motet), WAB. 23", "Bruckner: Te Deum; Motetten; 150. Psalm", "bruckner")]
    [InlineData("Semiramis, Wq. Anh. C/1: 3. Moderato", "Gluck: Don Juan - Semiramis", "gluck")]
    [InlineData("Furiant", "Smetana: Ma Vlast", "smetana")]
    [InlineData("\"L'amoroso\" Largo", "Vivaldi: Le quattro stagioni", "vivaldi")]
    [InlineData("XVIII", "Rachmaninoff: Piano Concerto 2 Rhapsody on a the", "rachmaninoff")]
    // 작품 번호가 같은 다른 사람의 곡
    [InlineData("6 Morceaux, Op. 19: IV. Nocturne", "Rachmaninov: Piano Concerto No. 3", "")]
    // 두 작품이 든 앨범
    [InlineData("2. Larghetto", "Chopin Piano Concerto No. 1 & 2", "chopin")]
    public void 확실하지_않으면_잇지_않는다(string title, string album, string expected) => Assert.Equal(expected, Find(title, album));

    [Fact]
    public void 연주자를_적힌_순서대로_찾는다()
    {
        Assert.Equal(["헤르베르트 폰 카라얀", "베를린 필하모닉"], matcher.Performers("Herbert von Karajan, Berliner Philharmoniker").Select(p => p.Name.Replace(" 관현악단", "").Replace("베를린 필하모니", "베를린 필하모닉").Replace("닉커", "닉")));
        Assert.Empty(matcher.Performers("아이유", null));
    }

    [Fact]
    public void 안내_자료에_빠진_것이_없다()
    {
        var g = Guide.Default;
        Assert.Equal(["바로크", "고전", "초기 낭만", "후기 낭만", "20세기"], g.Composers.Select(c => c.Era).Distinct());
        Assert.All(g.Composers, c => { Assert.NotNull(c.Article); Assert.Contains(g.Works, w => w.Composer == c.Key); });
        Assert.All(g.Works, w => { Assert.NotEmpty(w.Words); Assert.InRange(w.Year, 1600, 2001); });
        var articles = g.Composers.Select(c => c.Article).Concat(g.Works.Select(w => w.Article)).Concat(g.Performers.Select(p => p.Article)).OfType<Article>().ToArray();
        Assert.Equal(g.Composers.Count() + g.Works.Count() + g.Performers.Count(), articles.Length); // 설명이 없는 것이 없어야 한다
        Assert.All(articles, a =>
        {
            Assert.True(a.Text.Length >= 20, a.Title);
            Assert.DoesNotMatch(new Regex(@"\[\[|\]\]|\{\{|\}\}|'''|<ref|\(,"), a.Text); // 위키 문법이 남지 않아야 한다
            Assert.StartsWith($"https://{a.Lang}.wikipedia.org/", a.Url);
            Assert.Contains($"oldid={a.Revision}", a.Url);
        });
        // 찾는 말은 바꾼 모양 그대로 적혀 있어야 맞는다.
        Assert.All(g.Works.SelectMany(w => w.Words).SelectMany(w => w.TrimStart('~').Split('+')), w => Assert.Equal($" {w} ", Words.Normalize(w)));
    }
}
