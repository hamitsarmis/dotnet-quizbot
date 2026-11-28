using System.Text.Json;
using QuizBot.Questions;

namespace QuizBot.Tests;

/// <summary>
/// Guards the real question bank in <c>questions/*.json</c>. These tests read the files with
/// <see cref="JsonDocument"/> rather than through <see cref="QuestionLoader"/>, so a loader bug cannot hide a content bug.
/// </summary>
public sealed class QuestionContentTests
{
    private static readonly string QuestionsDir = Path.Combine(AppContext.BaseDirectory, "questions");

    /// <summary>Topics the bank is expected to cover; losing one entirely is almost certainly an editing mistake.</summary>
    private static readonly string[] ExpectedTopics =
    [
        "async", "di", "gc", "aspnetcore", "data", "csharp", "testing", "distributed", "design", "azure",
        "graphql", "schema-evolution", "mongodb", "architecture", "authorization", "operations", "behavioral", "exercise",
    ];

    private static readonly string[] RequiredFields = ["id", "topic", "difficulty", "question", "answer"];

    public static TheoryData<string> QuestionFiles()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(QuestionsDir, "*.json").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(path));
        }

        return data;
    }

    [Fact]
    public void QuestionFilesAreCopiedToTheTestOutput()
    {
        Assert.NotEmpty(QuestionFiles());
    }

    [Theory]
    [MemberData(nameof(QuestionFiles))]
    public void EveryFileParsesAsAnArrayOfObjects(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(QuestionsDir, file)));

        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.NotEqual(0, document.RootElement.GetArrayLength());
        Assert.All(document.RootElement.EnumerateArray(), e => Assert.Equal(JsonValueKind.Object, e.ValueKind));
    }

    [Fact]
    public void IdsAreUniqueAcrossFiles()
    {
        var duplicates = AllEntries()
            .GroupBy(e => e.Id)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key} in {string.Join(", ", g.Select(e => e.File))}")
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void RequiredFieldsAreNonEmpty()
    {
        var problems = new List<string>();
        foreach (var path in Directory.GetFiles(QuestionsDir, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var index = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                foreach (var field in RequiredFields)
                {
                    if (!element.TryGetProperty(field, out var value)
                        || value.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        problems.Add($"{Path.GetFileName(path)}[{index}].{field}");
                    }
                }

                index++;
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void DifficultiesAndTopicsUseTheAllowedValues()
    {
        var entries = AllEntries();

        Assert.All(entries, e => Assert.Contains(e.Difficulty, QuestionLoader.Difficulties));
        Assert.All(entries, e => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", e.Topic));
    }

    [Fact]
    public void AnswersFitInOneTelegramMessage()
    {
        var tooLong = AllEntries()
            .Where(e => e.Answer.Length > QuestionLoader.MaxAnswerLength)
            .Select(e => $"{e.Id} ({e.Answer.Length} chars)")
            .ToList();

        Assert.Empty(tooLong);
    }

    /// <summary>
    /// Answers may span paragraphs and contain multi-line code. <c>MessageSplitter</c> cuts long messages at blank
    /// lines and relies on a paragraph boundary never falling inside a tag, so a code span must not contain one;
    /// an unmatched backtick would be shown literally instead of opening a span.
    /// </summary>
    [Fact]
    public void CodeSpansAreClosedAndStayInsideOneParagraph()
    {
        var problems = new List<string>();
        foreach (var (location, text) in AllRenderedTexts())
        {
            var parts = text.Split('`');
            if (parts.Length % 2 == 0)
            {
                problems.Add($"{location}: unmatched backtick");
            }

            if (parts.Where((_, index) => index % 2 == 1).Any(code => code.Contains("\n\n", StringComparison.Ordinal)))
            {
                problems.Add($"{location}: blank line inside a code span");
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void EveryExpectedTopicHasAtLeastOneQuestion()
    {
        var topics = AllEntries().Select(e => e.Topic).ToHashSet();

        Assert.All(ExpectedTopics, topic => Assert.Contains(topic, topics));
    }

    [Fact]
    public void LoaderAcceptsTheWholeBank()
    {
        var questions = QuestionLoader.ReadDirectory(QuestionsDir);

        Assert.Equal(AllEntries().Count, questions.Count);
    }

    private sealed record Entry(string File, string Id, string Topic, string Difficulty, string Answer);

    private static List<Entry> AllEntries()
    {
        var entries = new List<Entry>();
        foreach (var path in Directory.GetFiles(QuestionsDir, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var element in document.RootElement.EnumerateArray())
            {
                entries.Add(new Entry(
                    Path.GetFileName(path),
                    Text(element, "id"),
                    Text(element, "topic"),
                    Text(element, "difficulty"),
                    Text(element, "answer")));
            }
        }

        return entries;
    }

    /// <summary>Every piece of text the formatter turns into Telegram HTML: question, answer and each follow-up.</summary>
    private static List<(string Location, string Text)> AllRenderedTexts()
    {
        var texts = new List<(string, string)>();
        foreach (var path in Directory.GetFiles(QuestionsDir, "*.json"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            foreach (var element in document.RootElement.EnumerateArray())
            {
                var id = Text(element, "id");
                texts.Add(($"{id}.question", Text(element, "question")));
                texts.Add(($"{id}.answer", Text(element, "answer")));

                if (element.TryGetProperty("followups", out var followups) && followups.ValueKind == JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var followup in followups.EnumerateArray())
                    {
                        texts.Add(($"{id}.followups[{index++}]", followup.GetString() ?? ""));
                    }
                }
            }
        }

        return texts;
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";
}
