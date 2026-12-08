using SmartWeighing.Desktop.Tests;

var tests = new (string Name, Action Run)[]
{
    (nameof(PurchaseStoreTests.SharedDatabase_CreatesExpectedSchemaAndMigrations_WithoutStockTables), () => RunPurchase(t => t.SharedDatabase_CreatesExpectedSchemaAndMigrations_WithoutStockTables())),
    (nameof(PurchaseStoreTests.SaveSupplier_PersistsAndEnforcesUniqueCode), () => RunPurchase(t => t.SaveSupplier_PersistsAndEnforcesUniqueCode())),
    (nameof(PurchaseStoreTests.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen), () => RunPurchase(t => t.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen())),
    (nameof(PurchaseStoreTests.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax), () => RunPurchase(t => t.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax())),
    (nameof(PurchaseStoreTests.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction), () => RunPurchase(t => t.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction())),
    (nameof(PurchaseStoreTests.CancelDraft_MarksCancelledAndBlocksFurtherEdits), () => RunPurchase(t => t.CancelDraft_MarksCancelledAndBlocksFurtherEdits())),
    (nameof(WebViewMessageParserTests.TryParse_AcceptsStringifiedJsonFromWebviewTs), () => new WebViewMessageParserTests().TryParse_AcceptsStringifiedJsonFromWebviewTs()),
    (nameof(WebViewMessageParserTests.TryParse_AcceptsObjectFormAndCaseInsensitiveKeys), () => new WebViewMessageParserTests().TryParse_AcceptsObjectFormAndCaseInsensitiveKeys()),
    (nameof(WebViewMessageParserTests.TryParse_RejectsMissingOrInvalidType_WhilePreservingRequestId), () => new WebViewMessageParserTests().TryParse_RejectsMissingOrInvalidType_WhilePreservingRequestId()),
    (nameof(WebViewMessageParserTests.TryParse_RejectsMalformedAndNonObjectMessages), () => new WebViewMessageParserTests().TryParse_RejectsMalformedAndNonObjectMessages()),
    (nameof(LocalPurchaseApiTests.HandleRequest_ValidatesHostAndAllowedOriginsWithoutWildcard), () => RunApi(t => t.HandleRequest_ValidatesHostAndAllowedOriginsWithoutWildcard())),
    (nameof(LocalPurchaseApiTests.HttpApi_SharesSqlitePurchasesProductsAndSuppliersWithStores), () => RunApi(t => t.HttpApi_SharesSqlitePurchasesProductsAndSuppliersWithStores())),
    (nameof(LocalPurchaseApiTests.HttpApi_RejectsInvalidRequestsWithoutMutatingDatabase), () => RunApi(t => t.HttpApi_RejectsInvalidRequestsWithoutMutatingDatabase())),
    (nameof(LocalPurchaseApiTests.HttpListener_RoundTripsAndHandlesPortConflictGracefully), () => RunApi(t => t.HttpListener_RoundTripsAndHandlesPortConflictGracefully())),
};

static void RunPurchase(Action<PurchaseStoreTests> run)
{
    using var suite = new PurchaseStoreTests();
    run(suite);
}

static void RunApi(Action<LocalPurchaseApiTests> run)
{
    using var suite = new LocalPurchaseApiTests();
    run(suite);
}

var passed = 0;
var failed = 0;

foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS  {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"FAIL  {name}: {ex.Message}");
        failed++;
    }
}

Console.WriteLine($"Summary: {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
