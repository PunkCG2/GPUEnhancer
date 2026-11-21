using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Missing_file_defaults()
    {
        var store = new JsonSettingsStore(_temp.File("settings.json"));

        Assert.Equal(new StoredSettings(null, true), store.Load());
    }

    [Fact]
    public void Roundtrip_keeps_values()
    {
        var store = new JsonSettingsStore(_temp.File("settings.json"));

        store.Save(new StoredSettings(@"D:\Fotos\Lote", false));

        Assert.Equal(new StoredSettings(@"D:\Fotos\Lote", false), store.Load());
    }

    [Fact]
    public void Save_creates_missing_folder()
    {
        string path = _temp.File("sub", "deeper", "settings.json");
        var store = new JsonSettingsStore(path);

        store.Save(new StoredSettings(null, true));

        Assert.True(File.Exists(path));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"batchFolder\":5,\"openFolderWhenDone\":\"no\"}")]
    public void Corrupt_or_unexpected_file_defaults(string content)
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, content);

        Assert.Equal(new StoredSettings(null, true), new JsonSettingsStore(path).Load());
    }

    [Fact]
    public void Wrong_field_type_keeps_the_valid_field()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":5,\"openFolderWhenDone\":false}");

        Assert.Equal(new StoredSettings(null, false), new JsonSettingsStore(path).Load());
    }

    [Fact]
    public void Save_overwrites_previous_values()
    {
        var store = new JsonSettingsStore(_temp.File("settings.json"));

        store.Save(new StoredSettings("A", true));
        store.Save(new StoredSettings("B", false));

        Assert.Equal(new StoredSettings("B", false), store.Load());
    }

    [Fact]
    public void Save_leaves_no_temp_file()
    {
        var store = new JsonSettingsStore(_temp.File("settings.json"));

        store.Save(new StoredSettings("A", true));

        string onlyFile = Assert.Single(Directory.GetFiles(_temp.Root));
        Assert.Equal("settings.json", Path.GetFileName(onlyFile));
    }

    [Fact]
    public void Unicode_paths_roundtrip()
    {
        var store = new JsonSettingsStore(_temp.File("carpeta ñ", "settings.json"));
        var value = new StoredSettings(@"D:\fotos ñandú\lote", true);

        store.Save(value);

        Assert.Equal(value, store.Load());
    }

    [Fact]
    public void Language_roundtrip()
    {
        var store = new JsonSettingsStore(_temp.File("settings.json"));

        store.Save(new StoredSettings(@"D:\Fotos\Lote", true, "pt-BR"));

        Assert.Equal(new StoredSettings(@"D:\Fotos\Lote", true, "pt-BR"), store.Load());
    }

    [Fact]
    public void Language_missing_is_null()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":null,\"openFolderWhenDone\":true}");

        Assert.Null(new JsonSettingsStore(path).Load().Language);
    }

    [Fact]
    public void Language_unknown_is_null_and_other_fields_are_kept()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":\"X\",\"openFolderWhenDone\":false,\"language\":\"fr\"}");

        Assert.Equal(new StoredSettings("X", false, null), new JsonSettingsStore(path).Load());
    }

    [Fact]
    public void Language_wrong_type_is_null_and_other_fields_are_kept()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":\"X\",\"openFolderWhenDone\":false,\"language\":5}");

        Assert.Equal(new StoredSettings("X", false, null), new JsonSettingsStore(path).Load());
    }

    [Fact]
    public void Language_code_is_read_in_any_case()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":null,\"openFolderWhenDone\":true,\"language\":\"pt-br\"}");

        Assert.Equal("pt-BR", new JsonSettingsStore(path).Load().Language);
    }

    [Fact]
    public void Old_file_without_language_still_loads()
    {
        string path = _temp.File("settings.json");
        File.WriteAllText(path, "{\"batchFolder\":\"D:\\\\Lote\",\"openFolderWhenDone\":false}");

        Assert.Equal(new StoredSettings(@"D:\Lote", false, null), new JsonSettingsStore(path).Load());
    }
}
