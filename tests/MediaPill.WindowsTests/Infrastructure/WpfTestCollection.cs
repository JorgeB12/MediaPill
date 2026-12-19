using Xunit;

namespace MediaPill.WindowsTests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class WpfTestCollection : ICollectionFixture<WpfApplicationLifetime>
{
    public const string Name = "Wpf STA";
}