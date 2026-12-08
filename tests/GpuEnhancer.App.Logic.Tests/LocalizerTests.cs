using System.Globalization;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class LocalizerTests
{
    [Fact]
    public void Indexer_returns_text_of_current_language()
    {
        var localizer = new Localizer(AppLanguage.En);
        Assert.Equal("Add files…", localizer["Queue_Add"]);

        localizer.Language = AppLanguage.PtBr;
        Assert.Equal("Adicionar arquivos…", localizer["Queue_Add"]);

        localizer.Language = AppLanguage.Es;
        Assert.Equal("Añadir…", localizer["Queue_Add"]);
    }

    [Fact]
    public void Changed_is_raised_once_per_real_change()
    {
        var localizer = new Localizer(AppLanguage.Es);
        int raised = 0;
        localizer.Changed += (_, _) => raised++;

        localizer.Language = AppLanguage.En;
        localizer.Language = AppLanguage.PtBr;

        Assert.Equal(2, raised);
    }

    [Fact]
    public void Changed_is_not_raised_for_same_language()
    {
        var localizer = new Localizer(AppLanguage.En);
        int raised = 0;
        localizer.Changed += (_, _) => raised++;

        localizer.Language = AppLanguage.En;

        Assert.Equal(0, raised);
    }

    [Fact]
    public void Unknown_key_throws()
    {
        var localizer = new Localizer(AppLanguage.Es);

        Assert.Throws<KeyNotFoundException>(() => localizer["Nope_Nothing"]);
    }

    [Fact]
    public void GetFor_reads_a_language_without_changing_the_current_one()
    {
        var localizer = new Localizer(AppLanguage.Es);

        Assert.Equal("Listo", Localizer.GetFor(AppLanguage.Es, "State_Done"));
        Assert.Equal("Done", Localizer.GetFor(AppLanguage.En, "State_Done"));
        Assert.Equal("Concluído", Localizer.GetFor(AppLanguage.PtBr, "State_Done"));
        Assert.Equal(AppLanguage.Es, localizer.Language);
    }

    [Fact]
    public void Format_numbers_follow_language()
    {
        Assert.Equal("1,5x", new Localizer(AppLanguage.Es).Format("Option_Factor", 1.5));
        Assert.Equal("1.5x", new Localizer(AppLanguage.En).Format("Option_Factor", 1.5));
        Assert.Equal("1,5x", new Localizer(AppLanguage.PtBr).Format("Option_Factor", 1.5));

        Assert.Equal("Vista previa: 2,5 s (máx. 10 % del video)", new Localizer(AppLanguage.Es).Format("Preview_Limit", 2.5, 10));
        Assert.Equal("Preview: 2.5 s (max. 10% of the video)", new Localizer(AppLanguage.En).Format("Preview_Limit", 2.5, 10));
    }

    [Fact]
    public void Thousands_separator_follows_culture()
    {
        Assert.Equal("1.240", string.Format(new Localizer(AppLanguage.Es).Culture, "{0:N0}", 1240));
        Assert.Equal("1,240", string.Format(new Localizer(AppLanguage.En).Culture, "{0:N0}", 1240));
        Assert.Equal(".", new Localizer(AppLanguage.Es).Culture.NumberFormat.NumberGroupSeparator);
        Assert.Equal(",", new Localizer(AppLanguage.En).Culture.NumberFormat.NumberGroupSeparator);
        Assert.Equal(".", new Localizer(AppLanguage.PtBr).Culture.NumberFormat.NumberGroupSeparator);
    }

    [Fact]
    public void Format_inserts_data_in_place_in_every_language()
    {
        Assert.Equal("Archivo 3 de 5 · quedan 0:45", new Localizer(AppLanguage.Es).Format("Msg_BatchProgress", 3, 5, "0:45"));
        Assert.Equal("File 3 of 5 · 0:45 left", new Localizer(AppLanguage.En).Format("Msg_BatchProgress", 3, 5, "0:45"));
        Assert.Equal("Arquivo 3 de 5 · restam 0:45", new Localizer(AppLanguage.PtBr).Format("Msg_BatchProgress", 3, 5, "0:45"));

        Assert.Equal("a.png: bad", new Localizer(AppLanguage.Es).Format("Msg_RowNotValid", "a.png", "bad"));
        Assert.Equal("a.png: bad", new Localizer(AppLanguage.En).Format("Msg_RowNotValid", "a.png", "bad"));
        Assert.Equal("Lote concluído: 2 prontos, 1 com erro, 3 cancelados",
            new Localizer(AppLanguage.PtBr).Format("Msg_RunFinishedCancelled", 2, 1, 3));
    }

    [Fact]
    public void Culture_per_language()
    {
        Assert.Equal("es-ES", new Localizer(AppLanguage.Es).Culture.Name);
        Assert.Equal("en-US", new Localizer(AppLanguage.En).Culture.Name);
        Assert.Equal("pt-BR", new Localizer(AppLanguage.PtBr).Culture.Name);
    }

    [Fact]
    public void Native_names()
    {
        Assert.Equal("Español", Localizer.NativeName(AppLanguage.Es));
        Assert.Equal("English", Localizer.NativeName(AppLanguage.En));
        Assert.Equal("Português (Brasil)", Localizer.NativeName(AppLanguage.PtBr));
    }

    [Fact]
    public void All_lists_the_three_languages_in_order()
    {
        Assert.Equal(new[] { AppLanguage.Es, AppLanguage.En, AppLanguage.PtBr }, Localizer.All);
    }

    [Fact]
    public void Keys_are_not_empty()
    {
        Assert.NotEmpty(Localizer.Keys);
        Assert.Contains("Queue_Add", Localizer.Keys);
    }
}
