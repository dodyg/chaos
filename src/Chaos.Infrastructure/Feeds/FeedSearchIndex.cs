using System.Text;
using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Rocket.Syndication.Parsing;
using Rowles.LeanCorpus.Analysis.Analysers;
using Rowles.LeanCorpus.Document;
using Rowles.LeanCorpus.Document.Fields;
using Rowles.LeanCorpus.Index.Indexer;
using Rowles.LeanCorpus.Search.Parsing;
using Rowles.LeanCorpus.Search;
using Rowles.LeanCorpus.Search.Queries;
using Rowles.LeanCorpus.Search.Searcher;
using Rowles.LeanCorpus.Store;

namespace Chaos.Infrastructure.Feeds;

/// <summary>
/// Full-text search over the articles with LeanCorpus. The index lives in its own folder next to the database and keeps, per
/// article, one analysed text field (title, feed name, author and the article text without markup) and a stored key. Hits come
/// back as keys; the articles themselves are read from the database. It is derived data: the refresher rebuilds it whenever its
/// article count differs from the database's.
/// </summary>
public sealed class FeedSearchIndex : IFeedSearch, IDisposable
{
    private const string TextField = "text";
    private const string KeyField = "key";
    private const string FeedField = "feed";
    private const char KeySeparator = '\u001f';
    private const int MaxTextChars = 200_000;

    private static readonly QueryParserOptions ParserOptions = QueryParserOptions.Default with
    {
        MaxInputChars = 1_000,
        MaxTokens = 64,
        MaxSyntaxDepth = 8,
        MaxQueryClauses = 64,
        MaxAnalysedTokens = 256,
        MaxFuzzyEdits = 2,
    };

    private readonly object _gate = new();
    private readonly MMapDirectory _directory;
    private readonly IndexWriter _writer;
    private readonly SearcherManager _searchers;

    public FeedSearchIndex(string directoryPath)
    {
        Directory.CreateDirectory(directoryPath);
        _directory = new MMapDirectory(directoryPath);
        _writer = new IndexWriter(_directory, new IndexWriterConfig());
        _writer.Commit(); // a searcher needs a commit to open, even for an empty index
        _searchers = new SearcherManager(_directory, new SearcherManagerConfig { RefreshInterval = TimeSpan.FromHours(1) });
    }

    private static string KeyOf(string feedId, string externalId) => feedId + KeySeparator + externalId;

    private static LeanDocument ToDocument(FeedSearchDocument item)
    {
        var text = new StringBuilder(item.Title).Append(' ').Append(item.FeedTitle).Append(' ').Append(item.Author).Append(' ');
        if (!string.IsNullOrEmpty(item.Html))
        {
            text.Append(HtmlUtils.StripHtml(item.Html));
        }

        var document = new LeanDocument();
        document.Add(new StringField(KeyField, KeyOf(item.FeedId, item.ExternalId), stored: true));
        document.Add(new StringField(FeedField, item.FeedId));
        document.Add(new Rowles.LeanCorpus.Document.Fields.TextField(TextField, text.Length > MaxTextChars ? text.ToString(0, MaxTextChars) : text.ToString()));
        return document;
    }

    public Task ReplaceFeedAsync(string feedId, IReadOnlyList<FeedSearchDocument> documents, CancellationToken ct)
    {
        lock (_gate)
        {
            // A delete is applied at commit to everything buffered, so it is committed before the new documents go in.
            _writer.DeleteDocuments(new TermQuery(FeedField, feedId));
            _writer.Commit();
            if (documents.Count > 0)
            {
                _writer.AddDocuments([.. documents.Select(ToDocument)]);
            }

            Publish();
        }

        return Task.CompletedTask;
    }

    public Task RemoveFeedsAsync(IReadOnlyList<string> feedIds, CancellationToken ct)
    {
        if (feedIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            foreach (var id in feedIds)
            {
                _writer.DeleteDocuments(new TermQuery(FeedField, id));
            }

            Publish();
        }

        return Task.CompletedTask;
    }

    public Task RebuildAsync(IReadOnlyList<FeedSearchDocument> documents, CancellationToken ct)
    {
        lock (_gate)
        {
            DeleteEverything();
            _writer.Commit();
            foreach (var batch in documents.Chunk(500))
            {
                _writer.AddDocuments([.. batch.Select(ToDocument)]);
            }

            Publish();
        }

        return Task.CompletedTask;
    }

    /// <summary>Deletes the documents of feeds that are no longer stored, whatever their ids are, by clearing what the index holds.</summary>
    private void DeleteEverything()
    {
        using var lease = _searchers.AcquireLease();
        var all = lease.Searcher.Search(new MatchAllDocsQuery(), Math.Max(1, lease.Searcher.Stats.LiveDocCount));
        var feeds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hit in all.ScoreDocs)
        {
            if (lease.Searcher.GetStoredFields(hit.DocId).TryGetValue(KeyField, out var keys) && keys.Count > 0)
            {
                feeds.Add(keys[0].Split(KeySeparator)[0]);
            }
        }

        foreach (var id in feeds)
        {
            _writer.DeleteDocuments(new TermQuery(FeedField, id));
        }
    }

    private void Publish()
    {
        _writer.Commit();
        _searchers.MaybeRefresh();
    }

    public Task<int> CountAsync(CancellationToken ct) =>
        Task.FromResult(_searchers.UsingSearcher(searcher => searcher.Count(new MatchAllDocsQuery())));

    public Task<IReadOnlyList<FeedItemKey>> SearchAsync(string text, int limit, CancellationToken ct)
    {
        var query = Compile(text);
        if (query is null)
        {
            return Task.FromResult<IReadOnlyList<FeedItemKey>>([]);
        }

        IReadOnlyList<FeedItemKey> keys = _searchers.UsingSearcher(searcher =>
        {
            var found = new List<FeedItemKey>();
            foreach (var hit in searcher.Search(query, limit).ScoreDocs)
            {
                if (searcher.GetStoredFields(hit.DocId).TryGetValue(KeyField, out var values) && values.Count > 0)
                {
                    var parts = values[0].Split(KeySeparator, 2);
                    if (parts.Length == 2)
                    {
                        found.Add(new FeedItemKey(parts[0], parts[1]));
                    }
                }
            }

            return found;
        });
        return Task.FromResult(keys);
    }

    /// <summary>
    /// Plain words must all match (<c>quick fox</c> means both). Anything with search syntax — quotes, +, -, AND/OR/NOT, wildcards,
    /// a field — goes to the parser as typed, and text the parser rejects is retried as plain words.
    /// </summary>
    private static Query? Compile(string text)
    {
        var parser = new QueryParser(TextField, new StandardAnalyser(), ParserOptions);
        var typed = text.Trim();
        if (typed.Length == 0)
        {
            return null;
        }

        var hasSyntax = typed.IndexOfAny(['"', '+', '-', '(', ')', ':', '*', '?', '~', '^', '/', '[', ']', '{', '}']) >= 0
            || typed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(word => word is "AND" or "OR" or "NOT");
        try
        {
            return parser.Parse(hasSyntax ? typed : AllWords(typed));
        }
        catch (QueryParseException)
        {
            try
            {
                return parser.Parse(AllWords(typed));
            }
            catch (QueryParseException)
            {
                return null;
            }
        }
    }

    private static string AllWords(string text)
    {
        var words = new string(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words.Select(word => "+" + word));
    }

    public void Dispose()
    {
        _searchers.Dispose();
        _writer.Dispose();
    }
}
