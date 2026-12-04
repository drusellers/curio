namespace ACM.Curio.Tests;

public partial class TransactionRecoveryHardeningTests
{
    [TestCase("decision")] [TestCase("checkpoint")]
    public void UnsupportedFeatureAuthorityBlocksBeforeCatalogAccessWithoutChangingData(string authority)
    {
        _connection.Dispose();
        var bytes = authority == "decision" ? CurioWalMetadataCodec.EncodeDecision(WalRegistryTests.Decision()) :
            CurioWalMetadataCodec.EncodeCheckpoint(WalRegistryTests.Checkpoint());
        File.WriteAllBytes(Owned(authority == "decision" ? "transaction.redo" : "wal.checkpoint"), bytes);
        // Make catalog access fail differently: the older reader must refuse authority first.
        File.WriteAllBytes(Owned("catalog.dat"), new byte[] { 0x7f });
        var snapshot = Directory.GetFiles(_path).ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
        var error = Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1))!;
        Assert.That(error.Message, authority == "decision" ? Does.Contain("journal") : Does.Contain("checkpoint"));
        foreach (var file in snapshot) Assert.That(File.ReadAllBytes(Owned(file.Key!)), Is.EqualTo(file.Value), file.Key);
    }

    [Test]
    public void RegistryFilenameAloneIsNotAnAdoptionGateOrMigration()
    {
        var before = LiveBytes(); _connection.Dispose();
        File.WriteAllBytes(Owned("wal.registry"), CurioWalMetadataCodec.EncodeRegistry(WalRegistryTests.Registry()));
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); Unchanged(before);
        Assert.That(_connection.AuditOwnership().Files.Single(file => file.Name == "wal.registry").Kind, Is.EqualTo("unrecognized"));
    }
}
