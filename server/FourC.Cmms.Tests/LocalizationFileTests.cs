using System.Text.Json;
using FourC.Cmms.Api.Infrastructure;

namespace FourC.Cmms.Tests;

/// <summary>
/// A message file with the same key twice in one object keeps only the last copy when it is read, so the first text is lost without a sound
/// (0.34.1: the web's text files lost the header bell's words this way). The same key in two different objects is fine.
/// </summary>
public class LocalizationFileTests
{
    [Fact]
    public void Localization_files_repeat_no_key()
    {
        var assembly = typeof(Translator).Assembly;
        var names = assembly.GetManifestResourceNames().Where(n => n.Contains(".Localization.") && n.EndsWith(".json")).ToList();
        Assert.NotEmpty(names);
        var repeats = new List<string>();
        foreach (var name in names)
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            repeats.AddRange(RepeatedKeys(ms.ToArray()).Select(k => $"{name}: {k}"));
        }
        Assert.Empty(repeats);
    }

    [Fact]
    public void The_scanner_finds_a_repeat_but_not_a_sibling()
    {
        Assert.Equal(["x"], RepeatedKeys("{\"x\":\"1\",\"x\":\"2\"}"u8.ToArray()));
        Assert.Empty(RepeatedKeys("{\"a\":{\"x\":\"1\"},\"b\":{\"x\":\"2\"},\"l\":[{\"x\":1},{\"x\":2}]}"u8.ToArray()));
    }

    private static List<string> RepeatedKeys(byte[] json)
    {
        var repeats = new List<string>();
        var sets = new Stack<HashSet<string>?>();
        var reader = new Utf8JsonReader(json);
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject: sets.Push([]); break;
                case JsonTokenType.StartArray: sets.Push(null); break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray: sets.Pop(); break;
                case JsonTokenType.PropertyName:
                    var key = reader.GetString()!;
                    if (sets.Peek()!.Add(key) == false) repeats.Add(key);
                    break;
            }
        }
        return repeats;
    }
}
