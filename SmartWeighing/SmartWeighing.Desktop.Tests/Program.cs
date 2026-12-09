using SmartWeighing.Desktop.Tests;

var tests = new (string Name, Action Run)[]
{
    (nameof(PurchaseStoreTests.SharedDatabase_CreatesExpectedSchemaAndMigrations_IncludingStockTables), () => RunPurchase(t => t.SharedDatabase_CreatesExpectedSchemaAndMigrations_IncludingStockTables())),
    (nameof(PurchaseStoreTests.SaveSupplier_PersistsAndEnforcesUniqueCode), () => RunPurchase(t => t.SaveSupplier_PersistsAndEnforcesUniqueCode())),
    (nameof(PurchaseStoreTests.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen), () => RunPurchase(t => t.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen())),
    (nameof(PurchaseStoreTests.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax), () => RunPurchase(t => t.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax())),
    (nameof(PurchaseStoreTests.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction), () => RunPurchase(t => t.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction())),
    (nameof(PurchaseStoreTests.CancelDraft_MarksCancelledAndBlocksFurtherEdits), () => RunPurchase(t => t.CancelDraft_MarksCancelledAndBlocksFurtherEdits())),
    (nameof(PurchaseStoreTests.Confirm_UpdatesStatusRecordsMovementsAndComputesWeightedAverageBalances), () => RunPurchase(t => t.Confirm_UpdatesStatusRecordsMovementsAndComputesWeightedAverageBalances())),
    (nameof(PurchaseStoreTests.Confirm_RejectsDuplicateOrCancelledConfirmationWithoutDoublePosting), () => RunPurchase(t => t.Confirm_RejectsDuplicateOrCancelledConfirmationWithoutDoublePosting())),
    (nameof(PurchaseStoreTests.Confirm_RejectsInvalidDraftsWithoutPartialUpdates), () => RunPurchase(t => t.Confirm_RejectsInvalidDraftsWithoutPartialUpdates())),
    (nameof(PurchaseStoreTests.Confirm_RollsBackReceiptStatusAndEarlierMovements_WhenLaterSqlWriteFails), () => RunPurchase(t => t.Confirm_RollsBackReceiptStatusAndEarlierMovements_WhenLaterSqlWriteFails())),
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
