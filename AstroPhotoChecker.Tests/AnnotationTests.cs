using AstroPhotoChecker.Astrometry;

namespace AstroPhotoChecker.Tests;

public class AnnotationTests
{
    private static readonly string[] Lines =
    [
        "ASTAP/CCDCIEL DEEPSKY DATABASE (test)",
        "RA[0..864000], DEC[-324000..324000], name(s), length [0.1 min], width[0.1 min], orientation[degrees]",
        "57,324000,NP_2000",
        "25643,148568,M31/NGC224/Andromeda_Galaxy,1891,617,35",
        "25609,146512,M32/NGC221,85,65,170",
        "24196,150101,M110/NGC205,195,120,170",
        "25643,148568,Fake_small_PGC,5,5,0",
        "165552,59433,Aldebaran/α_Tau",
    ];

    [Fact]
    public void Catalog_Parses_AndClassifies()
    {
        var objs = DeepSkyCatalog.Parse(Lines);
        Assert.Equal(5, objs.Count);   // 天の極の目印は除く
        var m31 = objs[0];
        Assert.Equal(SkyObjectKind.Messier, m31.Kind);
        Assert.Equal("M31", m31.ShortName);
        Assert.Equal("Andromeda Galaxy", m31.Names[2]);
        Assert.Equal(25643 / 10.0 / 3600 * 15, m31.RaDeg, 6);   // 00h42m44.3s
        Assert.Equal(148568 / 3600.0, m31.DecDeg, 6);           // +41°16′08″
        Assert.Equal(189.1, m31.MajorArcmin, 6);
        Assert.Equal(SkyObjectKind.Star, objs.Single(o => o.ShortName == "Aldebaran").Kind);
    }

    [Fact]
    public void Annotator_FindsObjectsInField_AtRightPlaces()
    {
        // M31 を中心に 2.775"/px、北が上・東が左（下の行から）
        double s = 2.775 / 3600;
        var w = new Wcs
        {
            CrPix1 = 3112.5, CrPix2 = 2084.5, CrVal1 = 25643 / 10.0 / 3600 * 15, CrVal2 = 148568 / 3600.0,
            Cd11 = -s, Cd12 = 0, Cd21 = 0, Cd22 = s, Width = 6224, Height = 4168, BottomUp = true,
        };
        var cat = DeepSkyCatalog.Parse(Lines);
        var list = Annotator.Find(w, CatalogOf(cat), scale: 0.5);
        var m31 = list.Single(a => a.Name == "M31");
        Assert.Equal(3111.5 * 0.5, m31.X, 1);
        Assert.Equal((4168 - 2084.5) * 0.5, m31.Y, 1);
        Assert.Equal(189.1 * 60 / 2.775 * 0.5, m31.MajorPx, 1);
        Assert.Contains(list, a => a.Name == "M32");
        Assert.DoesNotContain(list, a => a.Name == "Aldebaran");        // 写野の外
        Assert.DoesNotContain(list, a => a.Name == "Fake small PGC");   // 小さすぎる（メシエ・NGC・恒星以外）
        Assert.Equal("M31", list[0].Name);                               // メシエが先
    }

    private static DeepSkyCatalog CatalogOf(List<SkyObject> objs)
        => (DeepSkyCatalog)typeof(DeepSkyCatalog).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0]
            .Invoke([objs, "test"]);
}
