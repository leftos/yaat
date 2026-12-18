using Xunit;
using Yaat.Sim.Data.Airspace;

namespace Yaat.Sim.Tests;

public sealed class AirspaceDatabaseDefaultLoadTests
{
    [Fact]
    public void AFailedLoad_IsRetriedOnTheNextAccess()
    {
        int calls = 0;
        var database = new AirspaceDatabase([]);
        Lazy<AirspaceDatabase> loader = AirspaceDatabase.CreateDefaultLoader(() =>
        {
            calls++;
            if (calls == 1)
            {
                throw new InvalidOperationException("simulated load failure");
            }

            return database;
        });

        Assert.Throws<InvalidOperationException>(() => loader.Value);
        AirspaceDatabase second = loader.Value;
        Assert.Same(database, second);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void ACorruptBrotliFixture_NamesItsPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "yaat-airspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "corrupt.geojson.br");
            byte[] corrupt = new byte[64];
            Array.Fill(corrupt, (byte)0xFF);
            File.WriteAllBytes(path, corrupt);

            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => AirspaceDatabase.FromGeoJsonFiles([path]));
            Assert.Contains(path, ex.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
