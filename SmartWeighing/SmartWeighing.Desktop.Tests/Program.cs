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
    (nameof(PurchaseStoreTests.PostOpeningStock_PostsMovementUpdatesBalanceAndProjectsProductCurrentStock), () => RunPurchase(t => t.PostOpeningStock_PostsMovementUpdatesBalanceAndProjectsProductCurrentStock())),
    (nameof(PurchaseStoreTests.PostOpeningStock_EnforcesBatchAndExpiryTrackingRules_AndAllowsExpiredDates), () => RunPurchase(t => t.PostOpeningStock_EnforcesBatchAndExpiryTrackingRules_AndAllowsExpiredDates())),
    (nameof(PurchaseStoreTests.PostOpeningStock_AccumulatesMultipleEntriesOnSameLot_WithWeightedAverageCost), () => RunPurchase(t => t.PostOpeningStock_AccumulatesMultipleEntriesOnSameLot_WithWeightedAverageCost())),
    (nameof(PurchaseStoreTests.PostOpeningStock_RetriesWithSameRequestId_ReturnIdempotentlyWithoutDoubleCrediting), () => RunPurchase(t => t.PostOpeningStock_RetriesWithSameRequestId_ReturnIdempotentlyWithoutDoubleCrediting())),
    (nameof(PurchaseStoreTests.PostOpeningStock_RejectsMismatchedRequestIdReuseWithoutAlteringStock), () => RunPurchase(t => t.PostOpeningStock_RejectsMismatchedRequestIdReuseWithoutAlteringStock())),
    (nameof(PurchaseStoreTests.PostOpeningStock_RejectsInvalidInputsAndRollsBackTransaction), () => RunPurchase(t => t.PostOpeningStock_RejectsInvalidInputsAndRollsBackTransaction())),
    (nameof(OpeningStockBridgeTests.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently), () => RunOpeningBridge(t => t.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently())),
    (nameof(OpeningStockBridgeTests.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements), () => RunOpeningBridge(t => t.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements())),
    (nameof(ProductStoreTests.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero), () => RunProduct(t => t.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero())),
    (nameof(ProductStoreTests.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits), () => RunProduct(t => t.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits())),
    (nameof(ProductStoreTests.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance), () => RunProduct(t => t.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance())),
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

static void RunProduct(Action<ProductStoreTests> run)
{
    using var suite = new ProductStoreTests();
    run(suite);
}

static void RunApi(Action<LocalPurchaseApiTests> run)
{
    using var suite = new LocalPurchaseApiTests();
    run(suite);
}

static void RunOpeningBridge(Action<OpeningStockBridgeTests> run)
{
    using var suite = new OpeningStockBridgeTests();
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
