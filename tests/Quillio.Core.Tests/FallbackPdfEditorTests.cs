using Quillio.Core;

namespace Quillio.Core.Tests;

public sealed class FallbackPdfEditorTests
{
    private static readonly byte[] Pdf = new byte[] { 1, 2, 3 };

    /// <summary>Editor falso: devolve um resultado fixo ou lança a exceção pedida, e conta as chamadas.</summary>
    private sealed class FakeEditor : IPdfEditor
    {
        private readonly Func<byte[]> _result;
        public int Calls { get; private set; }
        public IReadOnlyList<int>? SeenIndexes { get; private set; }

        public FakeEditor(Func<byte[]> result) => _result = result;

        public static FakeEditor Returns(params byte[] bytes) => new(() => bytes);
        public static FakeEditor Throws(Exception ex) => new(() => throw ex);

        public byte[] RemovePages(ReadOnlyMemory<byte> pdf, IEnumerable<int> pageIndexes)
        {
            Calls++;
            SeenIndexes = pageIndexes.ToArray();
            return _result();
        }

        public byte[] InsertBlankPage(ReadOnlyMemory<byte> pdf, int atIndex)
        {
            Calls++;
            return _result();
        }

        public byte[] InsertPagesFrom(
            ReadOnlyMemory<byte> target, ReadOnlyMemory<byte> source, IEnumerable<int> sourcePageIndexes, int atIndex)
        {
            Calls++;
            SeenIndexes = sourcePageIndexes.ToArray();
            return _result();
        }
    }

    [Fact]
    public void WhenThePrimaryWorks_TheSecondaryIsNeverCalled()
    {
        var primary = FakeEditor.Returns(10);
        var secondary = FakeEditor.Returns(20);
        var editor = new FallbackPdfEditor(primary, secondary);

        Assert.Equal(new byte[] { 10 }, editor.InsertBlankPage(Pdf, 0));
        Assert.Equal(new byte[] { 10 }, editor.RemovePages(Pdf, new[] { 0 }));
        Assert.Equal(new byte[] { 10 }, editor.InsertPagesFrom(Pdf, Pdf, new[] { 0 }, 0));

        Assert.Equal(3, primary.Calls);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public void WhenThePrimaryCannotProcessThePdf_TheSecondaryDoesTheEdit()
    {
        var primary = FakeEditor.Throws(new PdfEditException("o principal não consegue"));
        var secondary = FakeEditor.Returns(20);
        var editor = new FallbackPdfEditor(primary, secondary);

        Assert.Equal(new byte[] { 20 }, editor.InsertBlankPage(Pdf, 0));
        Assert.Equal(new byte[] { 20 }, editor.RemovePages(Pdf, new[] { 0 }));
        Assert.Equal(new byte[] { 20 }, editor.InsertPagesFrom(Pdf, Pdf, new[] { 0 }, 0));

        Assert.Equal(3, primary.Calls);
        Assert.Equal(3, secondary.Calls);
    }

    [Fact]
    public void TheIndexesAreMaterializedSoBothEditorsSeeThemEvenFromASingleUseSequence()
    {
        var primary = FakeEditor.Throws(new PdfEditException("falhou"));
        var secondary = FakeEditor.Returns(20);
        var editor = new FallbackPdfEditor(primary, secondary);
        IEnumerable<int> OneShot() { yield return 3; yield return 5; }

        editor.RemovePages(Pdf, OneShot());

        Assert.Equal(new[] { 3, 5 }, primary.SeenIndexes);
        Assert.Equal(new[] { 3, 5 }, secondary.SeenIndexes); // sem a materialização, o segundo veria uma lista vazia
    }

    [Fact]
    public void WhenBothFail_ItThrowsAnEditErrorWithBothCauses()
    {
        var first = new PdfEditException("falha do principal");
        var second = new PdfEditException("falha do secundário");
        var editor = new FallbackPdfEditor(FakeEditor.Throws(first), FakeEditor.Throws(second));

        var ex = Assert.Throws<PdfEditException>(() => editor.InsertBlankPage(Pdf, 0));

        Assert.Equal("falha do principal", ex.Message);
        var causes = Assert.IsType<AggregateException>(ex.InnerException);
        Assert.Equal(new Exception[] { first, second }, causes.InnerExceptions.ToArray());
    }

    [Theory]
    [InlineData(typeof(ArgumentOutOfRangeException))]
    [InlineData(typeof(ArgumentException))]
    [InlineData(typeof(InvalidOperationException))]
    public void UsageErrorsFromThePrimary_DoNotTryTheSecondary(Type exceptionType)
    {
        var primary = FakeEditor.Throws((Exception)Activator.CreateInstance(exceptionType, "uso incorreto")!);
        var secondary = FakeEditor.Returns(20);
        var editor = new FallbackPdfEditor(primary, secondary);

        Assert.Throws(exceptionType, () => editor.RemovePages(Pdf, new[] { 0 }));

        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public void OpenFailures_AreNotRetried()
    {
        var primary = FakeEditor.Throws(new PdfOpenException(PdfOpenFailure.InvalidFormat, "não é um PDF"));
        var secondary = FakeEditor.Returns(20);
        var editor = new FallbackPdfEditor(primary, secondary);

        Assert.Throws<PdfOpenException>(() => editor.InsertBlankPage(Pdf, 0));

        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public void ConstructorRejectsNulls()
    {
        Assert.Throws<ArgumentNullException>(() => new FallbackPdfEditor(null!, PdfSharpEditor.Instance));
        Assert.Throws<ArgumentNullException>(() => new FallbackPdfEditor(PdfSharpEditor.Instance, null!));
    }
}
