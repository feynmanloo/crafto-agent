using Crafto.Abstractions;
using Xunit;

namespace Crafto.Agent.Tests;

public sealed class ProductDirectoryTests
{
    [Theory]
    [InlineData(false, "Crafto", "AvaloniaAssistant")]
    [InlineData(true, ".crafto", ".avaloniaassistant")]
    public void AlwaysUsesCraftoEvenWhenOnlyLegacyDataExists(bool hidden, string name, string oldName)
    {
        var root = Directory.CreateTempSubdirectory("crafto-paths-");
        try
        {
            var current = Path.Combine(root.FullName, name);
            var legacy = Path.Combine(root.FullName, oldName);
            Assert.Equal(current, ProductDirectories.Resolve(root.FullName, hidden));
            Directory.CreateDirectory(legacy);
            var marker = Path.Combine(legacy, "existing.txt");
            File.WriteAllText(marker, "old");
            Assert.Equal(current, ProductDirectories.Resolve(root.FullName, hidden));
            Assert.False(Directory.Exists(current));
            Directory.CreateDirectory(current);
            Assert.Equal(current, ProductDirectories.Resolve(root.FullName, hidden));
            Assert.Equal("old", File.ReadAllText(marker));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
