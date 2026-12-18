using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FRAME.Core;

public enum OutputFormat { Jpeg, WebP, Png, Tiff }

public sealed record VariantSettings(OutputFormat Format, int Level)
{
    public static VariantSettings Default(OutputFormat format) =>
        new(format, format switch { OutputFormat.Jpeg => 90, OutputFormat.WebP => 80, _ => 6 });

    public int Minimum => Format == OutputFormat.Png ? 0 : 1;
    public int Maximum => Format is OutputFormat.Png or OutputFormat.Tiff ? 9 : 100;
    public string FormatName => Format switch
    {
        OutputFormat.Jpeg => "JPEG",
        OutputFormat.WebP => "WebP",
        OutputFormat.Tiff => "TIFF",
        _ => "PNG"
    };
    public string ParameterName => Format switch
    {
        OutputFormat.Png => "Сжатие",
        OutputFormat.Tiff => "Сжатие ZIP",
        _ => "Качество"
    };
    public string FileSuffix => FormatName.ToLowerInvariant() + Level.ToString(CultureInfo.InvariantCulture);

    public void Validate()
    {
        if (!Enum.IsDefined(Format) || Level < Minimum || Level > Maximum)
            throw new InvalidDataException("Некорректные параметры сжатия.");
    }

    public static VariantSettings[] Defaults() =>
        [new(OutputFormat.Jpeg, 90), new(OutputFormat.Jpeg, 50), new(OutputFormat.Jpeg, 25),
         new(OutputFormat.WebP, 80), new(OutputFormat.Png, 6)];

    public static VariantSettings[] ParseModes(string modes)
    {
        if (string.IsNullOrWhiteSpace(modes))
            throw new InvalidDataException("Список режимов пуст.");

        return modes.Split(',', StringSplitOptions.TrimEntries).Select(mode =>
        {
            var format = mode switch
            {
                _ when mode.StartsWith("jpeg", StringComparison.OrdinalIgnoreCase) => OutputFormat.Jpeg,
                _ when mode.StartsWith("webp", StringComparison.OrdinalIgnoreCase) => OutputFormat.WebP,
                _ when mode.StartsWith("png", StringComparison.OrdinalIgnoreCase) => OutputFormat.Png,
                _ when mode.StartsWith("tiff", StringComparison.OrdinalIgnoreCase) => OutputFormat.Tiff,
                _ => throw new InvalidDataException($"Неизвестный режим «{mode}».")
            };
            var settings = Default(format);
            var suffix = mode.AsSpan(settings.FormatName.Length);
            if (suffix.Length > 0)
            {
                if (!int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out int level))
                    throw new InvalidDataException($"Некорректный режим «{mode}».");
                settings = settings with { Level = level };
            }
            settings.Validate();
            return settings;
        }).ToArray();
    }
}

public sealed record ComparisonState(string SourcePath, VariantSettings[] Variants, ViewState View)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter() },
        RespectRequiredConstructorParameters = true
    };

    public async Task SaveAsync(string path)
    {
        Validate();
        await LocalFile.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));
    }

    public static async Task<ComparisonState> LoadAsync(string path)
    {
        var state = JsonSerializer.Deserialize<ComparisonState>(await File.ReadAllTextAsync(path), JsonOptions)
            ?? throw new InvalidDataException("Файл состояния пуст.");
        state.Validate();
        return state with { SourcePath = Path.GetFullPath(state.SourcePath, Path.GetDirectoryName(Path.GetFullPath(path))!) };
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(SourcePath) || Variants is null || View is null)
            throw new InvalidDataException("В JSON отсутствуют данные сравнения.");
        foreach (var variant in Variants)
        {
            if (variant is null)
                throw new InvalidDataException("В JSON указан пустой вариант.");
            variant.Validate();
        }
        View.Validate();
    }
}
