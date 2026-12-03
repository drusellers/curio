using ACM.Curio.Indexes;
using ACM.Curio.Types;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ACM.Curio.Tests;

[TestFixture]
public class SourceOrganizationTests
{
    static string LibraryDirectory()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Curio.slnx"))) directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Run source guards from a repository checkout."), "src", "ACM.Curio");
    }
    static IEnumerable<string> Sources() => Directory.EnumerateFiles(LibraryDirectory(), "*.cs", SearchOption.AllDirectories)
        .Where(path => !Path.GetRelativePath(LibraryDirectory(), path).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"));
    static bool IsScopingContainer(BaseTypeDeclarationSyntax node) => node is TypeDeclarationSyntax type &&
        type.Modifiers.Any(SyntaxKind.PartialKeyword) && type.Members.Count > 0 && type.Members.All(member => member is BaseTypeDeclarationSyntax);

    [Test]
    public void EachEngineTypeHasADedicatedNamedFileIncludingNestedTypes()
    {
        var files = Sources().ToArray(); Assert.That(files, Is.Not.Empty);
        foreach (var path in files)
        {
            var syntax = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
            Assert.That(syntax.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, path);
            var implementations = syntax.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(node => !IsScopingContainer(node)).ToArray();
            Assert.That(implementations, Has.Length.EqualTo(1), path);
            var node = implementations.Single();
            var name = string.Join('.', node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Reverse().Append(node).Select(type => type.Identifier.Text));
            var filename = Path.GetFileNameWithoutExtension(path);
            // A partial method group may use Type.Topic.cs; nested implementations use Outer.Inner.cs.
            Assert.That(filename == name || filename.StartsWith(name + ".", StringComparison.Ordinal), Is.True, $"{path}: expected {name}.cs");
        }
    }
    [Test]
    public void EngineSubfoldersAndNamespacesAgree()
    {
        foreach (var path in Sources())
        {
            var relative = Path.GetRelativePath(LibraryDirectory(), path);
            var folder = Path.GetDirectoryName(relative);
            var expected = string.IsNullOrEmpty(folder) ? "ACM.Curio" : "ACM.Curio." + folder.Replace(Path.DirectorySeparatorChar, '.');
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetCompilationUnitRoot();
            Assert.That(root.Members.OfType<FileScopedNamespaceDeclarationSyntax>().Single().Name.ToString(), Is.EqualTo(expected), relative);
        }
    }
    [Test]
    public void ColumnValueTypesAndIndexesLiveOnlyInTheirDedicatedNamespaces()
    {
        foreach (var type in new[] { typeof(CurioColumnType), typeof(CurioColumn), typeof(CurioValue), typeof(CurioValue.Int64),
                     typeof(CurioValue.Text), typeof(CurioValue.DateTimeValue), typeof(CurioValue.DateTimeZ), typeof(CurioValue.Duration),
                     typeof(CurioValue.NullValue), typeof(CurioTemporal), typeof(CurioValueComparer) })
            Assert.That(type.Namespace, Is.EqualTo("ACM.Curio.Types"), type.Name);
        foreach (var type in new[] { typeof(CurioIndex), typeof(CurioIndexCatalog), typeof(CurioIndexDefinition), typeof(CurioIndexInfo) })
            Assert.That(type.Namespace, Is.EqualTo("ACM.Curio.Indexes"), type.Name);
        var assembly = typeof(CurioConnection).Assembly;
        Assert.That(assembly.GetReferencedAssemblies().Any(name => name.Name!.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)), Is.False);
        Assert.That(assembly.GetType("ACM.Curio.Indexes.CurioBPlusTree"), Is.Not.Null);
        foreach (var name in new[] { "CurioValue", "CurioColumn", "CurioColumnType", "CurioTemporal", "CurioValueComparer", "CurioIndex", "CurioIndexCatalog", "CurioIndexDefinition", "CurioIndexInfo", "CurioBPlusTree" })
            Assert.That(assembly.GetType("ACM.Curio." + name), Is.Null, name);
    }
    [Test]
    public void NestedApiNamesAndStorageTypeCodesRemainUnchanged()
    {
        Assert.That(typeof(CurioValue.Int64).DeclaringType, Is.EqualTo(typeof(CurioValue)));
        Assert.That(typeof(CurioPredicate.Compare).DeclaringType, Is.EqualTo(typeof(CurioPredicate)));
        Assert.That(typeof(CurioScalarExpression.Column).DeclaringType, Is.EqualTo(typeof(CurioScalarExpression)));
        Assert.That(Enum.GetValues<CurioColumnType>().Select(value => (int)value), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
        Assert.That((int)CurioPageHeader.CurioFormatVersion.MutableSlots, Is.EqualTo(2));
    }
}
