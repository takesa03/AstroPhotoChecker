using AstroPhotoChecker.Core.Charts;

namespace AstroPhotoChecker.Tests;

/// <summary>グラフの色分けのためのフィルター名の判別。</summary>
public class FilterNamesTests
{
    [Theory]
    [InlineData("L", FilterKind.L)]
    [InlineData("Lum", FilterKind.L)]
    [InlineData("Luminance", FilterKind.L)]
    [InlineData("R", FilterKind.R)]
    [InlineData("Red", FilterKind.R)]
    [InlineData("G", FilterKind.G)]
    [InlineData("B", FilterKind.B)]
    [InlineData("Ha", FilterKind.Ha)]
    [InlineData("H-alpha 7nm", FilterKind.Ha)]
    [InlineData("Ha_3nm", FilterKind.Ha)]
    [InlineData("Halpha", FilterKind.Ha)]
    [InlineData("OIII", FilterKind.OIII)]
    [InlineData("OIII 6.5nm", FilterKind.OIII)]
    [InlineData("O3", FilterKind.OIII)]
    [InlineData("SII", FilterKind.SII)]
    [InlineData("S2 3nm", FilterKind.SII)]
    [InlineData("DBP", FilterKind.DualBand)]
    [InlineData("L-eXtreme", FilterKind.DualBand)]
    [InlineData("L-Enhance", FilterKind.DualBand)]
    [InlineData("Dual Band", FilterKind.DualBand)]
    [InlineData("QBP", FilterKind.QuadBand)]
    [InlineData("Quad Band", FilterKind.QuadBand)]
    [InlineData("OSC", FilterKind.Unfiltered)]
    [InlineData("NoFilter", FilterKind.Unfiltered)]
    [InlineData("UV/IR Cut", FilterKind.Other)]
    [InlineData("Shuttle", FilterKind.Other)]
    public void Classify(string name, FilterKind expected) => Assert.Equal(expected, FilterNames.Classify(name));
}
