using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React database artifact. The tool is routed by its stable
/// manifest id and must expose scoped, accessible row-grid/editor/save controls in
/// the generated bundle. These are exact selector tokens, not generic substring checks.
/// </summary>
public class DatabaseToolBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".database-tool .database-grid",
        ".database-tool .database-selector",
        ".database-tool .database-current",
        ".database-tool .database-cell-editor",
        ".database-tool .database-add-row",
        ".database-tool .database-delete-row",
        ".database-tool .database-save",
        ".database-tool .database-error",
    };

    private static readonly string[] InlineEditTokens =
    {
        "aria-label=\"Database\"",
        "aria-label=\"Select database\"",
        "database-current",
        "DatabaseCell",
        "database-cell-editor",
        "onBlur",
        "onKeyDown",
        "database.row.set",
        "field.kind === 'boolean'",
        "field.kind === 'enum'",
    };

    private static readonly string[] CommandIds =
    {
        "database.list",
        "database.describe",
        "database.row.add",
        "database.row.set",
        "database.row.remove",
        "database.save",
        "database.create",
    };

    private static readonly string[] AccessibleLabels =
    {
        "Database",
        "New database name",
        "Data component type",
        "Create Database",
        "Add Row",
        "Delete Row",
        "Save Database",
        "Select row",
    };

    [Fact]
    public void ShippedBundleContainsScopedDatabaseSelectors()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleDatabaseControls()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("aria-label", bundle, StringComparison.Ordinal);
        Assert.Contains("role:\"alert\"", bundle, StringComparison.Ordinal);
        foreach (var label in AccessibleLabels)
        {
            Assert.Contains(label, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRoutesStableDatabaseIdAndUsesOnlyDatabaseCommands()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());
        var hostSource = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "ToolHost.jsx"));

        Assert.Contains("import DatabaseTool from './DatabaseTool.jsx'", hostSource, StringComparison.Ordinal);
        Assert.Contains("database: DatabaseTool", hostSource, StringComparison.Ordinal);
        foreach (var commandId in CommandIds)
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DatabaseToolDeclaresReactViewConfig()
    {
        var viewsPath = Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "tools",
            "builtins",
            "database",
            "views.json");

        Assert.True(File.Exists(viewsPath), $"Missing database view config: {viewsPath}");
        var views = File.ReadAllText(viewsPath);
        Assert.Contains("\"kind\"", views, StringComparison.Ordinal);
        Assert.Contains("\"source\"", views, StringComparison.Ordinal);
        Assert.Contains("\"refreshOn\"", views, StringComparison.Ordinal);
        Assert.Contains("DatabaseChanged", views, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseSourceUsesSelectorAndInlineCellCommits()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));

        foreach (var token in InlineEditTokens)
        {
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DatabaseCellDraftsUntilBlurOrEnter()
    {
        var body = DatabaseCellSource();
        var textStart = body.IndexOf("type={field.kind === 'number' ? 'number' : 'text'}", StringComparison.Ordinal);
        Assert.True(textStart >= 0, "Missing DatabaseCell text input branch.");
        var textBranch = body.Substring(textStart);

        Assert.Contains("const [draft, setDraft] = useState(rawValue);", body, StringComparison.Ordinal);
        Assert.Contains("onChange={(event) => setDraft(event.target.value)}", textBranch, StringComparison.Ordinal);
        Assert.Contains("onBlur={commit}", textBranch, StringComparison.Ordinal);
        Assert.Contains("if (event.key !== 'Enter') return;", textBranch, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "onChange={(event) => onCommit(field, event.target.value)}",
            textBranch,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseCellCommitOnlyAdvancesAfterSuccessfulRowSet()
    {
        var body = DatabaseCellSource();
        var commitStart = body.IndexOf("const commit = async", StringComparison.Ordinal);
        var commitEnd = body.IndexOf("if (field.kind === 'boolean')", commitStart, StringComparison.Ordinal);
        Assert.True(commitStart >= 0 && commitEnd > commitStart, "Missing DatabaseCell commit block.");
        var commit = body.Substring(commitStart, commitEnd - commitStart);

        Assert.Contains("const committingRef = useRef(false);", body, StringComparison.Ordinal);
        Assert.Contains("await onCommit(field, pending);", commit, StringComparison.Ordinal);
        Assert.Contains("accepted === false", commit, StringComparison.Ordinal);
        Assert.Contains("setDraft(rawValue);", commit, StringComparison.Ordinal);
        Assert.Contains("committedRef.current = rawValue;", commit, StringComparison.Ordinal);
        Assert.DoesNotContain("committedRef.current = draft;", commit, StringComparison.Ordinal);

        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var commitFieldStart = source.IndexOf("const commitField =", StringComparison.Ordinal);
        var commitFieldEnd = source.IndexOf("const removeRow =", commitFieldStart, StringComparison.Ordinal);
        Assert.True(commitFieldStart >= 0 && commitFieldEnd > commitFieldStart, "Missing commitField block.");
        var commitField = source.Substring(commitFieldStart, commitFieldEnd - commitFieldStart);
        Assert.Contains("return true;", commitField, StringComparison.Ordinal);
        Assert.Contains("return false;", commitField, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseCommitDoesNotRestoreStaleRowSelection()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var start = source.IndexOf("const commitField =", StringComparison.Ordinal);
        var end = source.IndexOf("const removeRow =", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "Missing commitField source block.");
        var body = source.Substring(start, end - start);

        Assert.DoesNotContain(
            "selectedAssetIdRef.current = selectedRow.assetId;",
            body,
            StringComparison.Ordinal);
        Assert.Contains("applyDetail(dto);", body, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseSaveWaitsForPendingFieldCommitWithoutDisablingSave()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var commitStart = source.IndexOf("const commitField =", StringComparison.Ordinal);
        var commitEnd = source.IndexOf("const removeRow =", commitStart, StringComparison.Ordinal);
        Assert.True(commitStart >= 0 && commitEnd > commitStart, "Missing commitField source block.");
        var commitField = source.Substring(commitStart, commitEnd - commitStart);

        var saveStart = source.IndexOf("const saveDatabase =", StringComparison.Ordinal);
        var saveEnd = source.IndexOf("return (", saveStart, StringComparison.Ordinal);
        Assert.True(saveStart >= 0 && saveEnd > saveStart, "Missing saveDatabase source block.");
        var saveDatabase = source.Substring(saveStart, saveEnd - saveStart);

        Assert.DoesNotContain("setBusy(true);", commitField, StringComparison.Ordinal);
        Assert.Contains("pendingCommitRef.current =", commitField, StringComparison.Ordinal);
        Assert.Contains("await pendingCommitRef.current;", saveDatabase, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseCommitQueueGuardsStaleDatabaseAndFailedEdits()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var componentStart = source.IndexOf("export default function DatabaseTool()", StringComparison.Ordinal);
        var applyDetailEnd = source.IndexOf("const refresh =", componentStart, StringComparison.Ordinal);
        Assert.True(componentStart >= 0 && applyDetailEnd > componentStart, "Missing DatabaseTool state block.");
        var state = source.Substring(componentStart, applyDetailEnd - componentStart);

        var selectStart = source.IndexOf("const selectDatabase =", StringComparison.Ordinal);
        var selectEnd = source.IndexOf("const chooseType =", selectStart, StringComparison.Ordinal);
        Assert.True(selectStart >= 0 && selectEnd > selectStart, "Missing selectDatabase block.");
        var selectDatabase = source.Substring(selectStart, selectEnd - selectStart);

        var addStart = source.IndexOf("const addRow =", StringComparison.Ordinal);
        var addEnd = source.IndexOf("const commitField =", addStart, StringComparison.Ordinal);
        Assert.True(addStart >= 0 && addEnd > addStart, "Missing addRow block.");
        var mutations = source.Substring(addStart, addEnd - addStart);

        var commitStart = source.IndexOf("const commitField =", StringComparison.Ordinal);
        var commitEnd = source.IndexOf("const removeRow =", commitStart, StringComparison.Ordinal);
        Assert.True(commitStart >= 0 && commitEnd > commitStart, "Missing commitField block.");
        var commitField = source.Substring(commitStart, commitEnd - commitStart);

        var saveStart = source.IndexOf("const saveDatabase =", StringComparison.Ordinal);
        var saveEnd = source.IndexOf("return (", saveStart, StringComparison.Ordinal);
        Assert.True(saveStart >= 0 && saveEnd > saveStart, "Missing saveDatabase block.");
        var saveDatabase = source.Substring(saveStart, saveEnd - saveStart);

        Assert.Contains("const [committing, setCommitting] = useState(false);", state, StringComparison.Ordinal);
        Assert.Contains("const failedCommitsRef = useRef(new Map());", state, StringComparison.Ordinal);
        Assert.Contains("await pendingCommitRef.current;", selectDatabase, StringComparison.Ordinal);
        Assert.Contains("await pendingCommitRef.current;", mutations, StringComparison.Ordinal);
        Assert.Contains("selectedNameRef.current === databaseName", commitField, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current.delete(", commitField, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current.set(", commitField, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current.size > 0", saveDatabase, StringComparison.Ordinal);

        var busyOrCommittingCount = 0;
        var index = 0;
        while ((index = source.IndexOf("disabled={busy || committing}", index, StringComparison.Ordinal)) >= 0)
        {
            busyOrCommittingCount++;
            index += "disabled={busy || committing}".Length;
        }
        Assert.True(busyOrCommittingCount >= 4, "Selector/create/add/delete must stay disabled while a commit is in flight.");
        Assert.Contains("disabled={busy}", saveDatabase == string.Empty ? source : source.Substring(saveEnd), StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseFailedCommitsAreDismissibleAndDetailGenerationGuarded()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));

        var componentStart = source.IndexOf("export default function DatabaseTool()", StringComparison.Ordinal);
        var stateEnd = source.IndexOf("const applyDetail =", componentStart, StringComparison.Ordinal);
        Assert.True(componentStart >= 0 && stateEnd > componentStart, "Missing DatabaseTool state block.");
        var state = source.Substring(componentStart, stateEnd - componentStart);

        var refreshStart = source.IndexOf("const refresh =", StringComparison.Ordinal);
        var refreshEnd = source.IndexOf("const useEffect =", refreshStart, StringComparison.Ordinal);
        if (refreshEnd < 0) refreshEnd = source.IndexOf("useEffect(() => {", refreshStart, StringComparison.Ordinal);
        Assert.True(refreshStart >= 0 && refreshEnd > refreshStart, "Missing refresh block.");
        var refresh = source.Substring(refreshStart, refreshEnd - refreshStart);

        var createStart = source.IndexOf("const createDatabase =", StringComparison.Ordinal);
        var createEnd = source.IndexOf("const addRow =", createStart, StringComparison.Ordinal);
        Assert.True(createStart >= 0 && createEnd > createStart, "Missing createDatabase block.");
        var createDatabase = source.Substring(createStart, createEnd - createStart);

        var addStart = source.IndexOf("const addRow =", StringComparison.Ordinal);
        var addEnd = source.IndexOf("const commitField =", addStart, StringComparison.Ordinal);
        Assert.True(addStart >= 0 && addEnd > addStart, "Missing addRow block.");
        var addRow = source.Substring(addStart, addEnd - addStart);

        var commitStart = source.IndexOf("const commitField =", StringComparison.Ordinal);
        var commitEnd = source.IndexOf("const removeRow =", commitStart, StringComparison.Ordinal);
        Assert.True(commitStart >= 0 && commitEnd > commitStart, "Missing commitField block.");
        var commitField = source.Substring(commitStart, commitEnd - commitStart);

        var removeStart = source.IndexOf("const removeRow =", StringComparison.Ordinal);
        var removeEnd = source.IndexOf("const saveDatabase =", removeStart, StringComparison.Ordinal);
        Assert.True(removeStart >= 0 && removeEnd > removeStart, "Missing removeRow block.");
        var removeRow = source.Substring(removeStart, removeEnd - removeStart);

        var saveStart = source.IndexOf("const saveDatabase =", StringComparison.Ordinal);
        var saveEnd = source.IndexOf("return (", saveStart, StringComparison.Ordinal);
        Assert.True(saveStart >= 0 && saveEnd > saveStart, "Missing saveDatabase block.");
        var saveDatabase = source.Substring(saveStart, saveEnd - saveStart);

        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));
        var dismissStart = css.IndexOf(".database-tool .database-dismiss-failures {", StringComparison.Ordinal);
        Assert.True(dismissStart >= 0, "Missing dismiss-failed-edits button rule.");
        var dismissEnd = css.IndexOf('}', dismissStart);
        Assert.True(dismissEnd > dismissStart, "Unclosed dismiss-failed-edits button rule.");
        var dismissRule = css.Substring(dismissStart, dismissEnd - dismissStart);

        Assert.Contains("const previousName =", refresh, StringComparison.Ordinal);
        Assert.Contains("if (name !== previousName) failedCommitsRef.current.clear();", refresh, StringComparison.Ordinal);
        Assert.Contains("const detailVersionRef = useRef(0);", state, StringComparison.Ordinal);
        Assert.Contains("detailVersionRef.current += 1;", refresh, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current", refresh, StringComparison.Ordinal);
        Assert.Contains("detailVersionRef.current += 1;", commitField, StringComparison.Ordinal);
        Assert.Contains("detailVersion === detailVersionRef.current", commitField, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current.delete(", removeRow, StringComparison.Ordinal);
        Assert.Contains("failedCommitsRef.current.size > 0", saveDatabase, StringComparison.Ordinal);
        Assert.Contains("const clearFailedCommits =", source, StringComparison.Ordinal);
        Assert.Contains("Dismiss failed edits", source, StringComparison.Ordinal);
        Assert.Contains("margin-left", dismissRule, StringComparison.Ordinal);

        Assert.Contains("if (!mountedRef.current) return;", createDatabase, StringComparison.Ordinal);
        Assert.Contains("if (!mountedRef.current) return;", addRow, StringComparison.Ordinal);
        Assert.Contains("if (!mountedRef.current) return;", removeRow, StringComparison.Ordinal);
        Assert.Contains("if (!mountedRef.current) return;", saveDatabase, StringComparison.Ordinal);
    }

    [Fact]
    public void DatabaseToolUsesSingleGridLayout()
    {
        var css = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var bundle = ReadGeneratedBundle();

        var rule = FindCssRule(css, ".database-tool");
        Assert.Contains("grid-template-columns: minmax(0, 1fr)", rule, StringComparison.Ordinal);
        Assert.DoesNotContain("database-row-editor", css, StringComparison.Ordinal);
        Assert.DoesNotContain("database-editor-header", css, StringComparison.Ordinal);
        Assert.DoesNotContain("database-row-editor", source, StringComparison.Ordinal);
        Assert.DoesNotContain("database-row-editor", bundle, StringComparison.Ordinal);
        Assert.DoesNotContain("database-editor-header", bundle, StringComparison.Ordinal);
    }

    private static string DatabaseCellSource()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "DatabaseTool.jsx"));
        var start = source.IndexOf("function DatabaseCell(", StringComparison.Ordinal);
        var fieldEnd = source.IndexOf("function DatabaseField(", StringComparison.Ordinal);
        var componentEnd = source.IndexOf("export default function DatabaseTool()", StringComparison.Ordinal);
        var end = fieldEnd >= 0 ? fieldEnd : componentEnd;
        Assert.True(start >= 0 && end > start, "Missing DatabaseCell source block.");
        return source.Substring(start, end - start);
    }

    private static string FindCssRule(string css, string selector)
    {
        var index = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(index >= 0, $"Missing CSS rule for {selector}.");
        var end = css.IndexOf('}', index);
        Assert.True(end > index, $"Unclosed CSS rule for {selector}.");
        return css.Substring(index, end - index);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
