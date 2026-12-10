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
    (nameof(PurchaseStoreTests.PostStockAdjustment_WritesOffExpiredLotViaWastageAndAppliesCountVarianceWithRollbackAndIdempotency), () => RunPurchase(t => t.PostStockAdjustment_WritesOffExpiredLotViaWastageAndAppliesCountVarianceWithRollbackAndIdempotency())),
    (nameof(OpeningStockBridgeTests.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently), () => RunOpeningBridge(t => t.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently())),
    (nameof(OpeningStockBridgeTests.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements), () => RunOpeningBridge(t => t.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements())),
    (nameof(ProductStoreTests.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero), () => RunProduct(t => t.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero())),
    (nameof(ProductStoreTests.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits), () => RunProduct(t => t.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits())),
    (nameof(ProductStoreTests.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance), () => RunProduct(t => t.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance())),
    (nameof(ProductStoreTests.ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal), () => RunProduct(t => t.ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal())),
    (nameof(SaleStoreTests.FinalizeSale_SelectsNonExpiredLotsByFefoDeductsLedgerAndProjectsProductsStock), () => RunSale(t => t.FinalizeSale_SelectsNonExpiredLotsByFefoDeductsLedgerAndProjectsProductsStock())),
    (nameof(SaleStoreTests.FinalizeSale_RejectsExpiredOnlyStockAndCumulativeInsufficientCartWithoutPartialWrites), () => RunSale(t => t.FinalizeSale_RejectsExpiredOnlyStockAndCumulativeInsufficientCartWithoutPartialWrites())),
    (nameof(SaleStoreTests.FinalizeSale_RetriesIdempotentlyAndRejectsMismatchedKeyOrInvalidInputs), () => RunSale(t => t.FinalizeSale_RetriesIdempotentlyAndRejectsMismatchedKeyOrInvalidInputs())),
    (nameof(SaleStoreTests.PostReturn_ResellableRestocksOriginalFefoLotsWithCostSnapshotAndAllowsResale), () => RunSale(t => t.PostReturn_ResellableRestocksOriginalFefoLotsWithCostSnapshotAndAllowsResale())),
    (nameof(SaleStoreTests.PostReturn_DiscountedInvoiceComputesProportionalPaiseAndFinalPartialReconcilesExactGrandTotal), () => RunSale(t => t.PostReturn_DiscountedInvoiceComputesProportionalPaiseAndFinalPartialReconcilesExactGrandTotal())),
    (nameof(SaleStoreTests.PostReturn_SpoiledDamagedExpiredRecordWasteWithoutStockIncrease_AndBlocksResellableExpiredLot), () => RunSale(t => t.PostReturn_SpoiledDamagedExpiredRecordWasteWithoutStockIncrease_AndBlocksResellableExpiredLot())),
    (nameof(SaleStoreTests.PostReturn_EnforcesIdempotencyConflictRollbackAndValidation), () => RunSale(t => t.PostReturn_EnforcesIdempotencyConflictRollbackAndValidation())),
    (nameof(SaleStoreTests.ListSalesAndGetContext_FilterBySearchDatePaymentAndReturnCompleteSnapshotWithoutStockMutation), () => RunSale(t => t.ListSalesAndGetContext_FilterBySearchDatePaymentAndReturnCompleteSnapshotWithoutStockMutation())),
    (nameof(SaleStoreTests.HeldBills_PersistAcrossReopenIdempotencyUpdateDiscardAndZeroStockMutation), () => RunSale(t => t.HeldBills_PersistAcrossReopenIdempotencyUpdateDiscardAndZeroStockMutation())),
    (nameof(SaleStoreTests.HeldBills_PreservesPriceSnapshotSupportsExplicitRepriceAndPreventsConcurrentOrDoubleCheckout), () => RunSale(t => t.HeldBills_PreservesPriceSnapshotSupportsExplicitRepriceAndPreventsConcurrentOrDoubleCheckout())),
    (nameof(SaleStoreTests.Shifts_TracksCashAndNonCashSalesRefundsMovementsReconciliationDiscrepanciesAndReopenPersistence), () => RunSale(t => t.Shifts_TracksCashAndNonCashSalesRefundsMovementsReconciliationDiscrepanciesAndReopenPersistence())),
    (nameof(WebViewMessageParserTests.TryParse_AcceptsStringifiedJsonFromWebviewTs), () => new WebViewMessageParserTests().TryParse_AcceptsStringifiedJsonFromWebviewTs()),
    (nameof(WebViewMessageParserTests.TryParse_AcceptsObjectFormAndCaseInsensitiveKeys), () => new WebViewMessageParserTests().TryParse_AcceptsObjectFormAndCaseInsensitiveKeys()),
    (nameof(WebViewMessageParserTests.TryParse_RejectsMissingOrInvalidType_WhilePreservingRequestId), () => new WebViewMessageParserTests().TryParse_RejectsMissingOrInvalidType_WhilePreservingRequestId()),
    (nameof(WebViewMessageParserTests.TryParse_RejectsMalformedAndNonObjectMessages), () => new WebViewMessageParserTests().TryParse_RejectsMalformedAndNonObjectMessages()),
    (nameof(LocalPurchaseApiTests.HandleRequest_ValidatesHostAndAllowedOriginsWithoutWildcard), () => RunApi(t => t.HandleRequest_ValidatesHostAndAllowedOriginsWithoutWildcard())),
    (nameof(LocalPurchaseApiTests.HttpApi_SharesSqlitePurchasesProductsAndSuppliersWithStores), () => RunApi(t => t.HttpApi_SharesSqlitePurchasesProductsAndSuppliersWithStores())),
    (nameof(LocalPurchaseApiTests.HttpApi_RejectsInvalidRequestsWithoutMutatingDatabase), () => RunApi(t => t.HttpApi_RejectsInvalidRequestsWithoutMutatingDatabase())),
    (nameof(LocalPurchaseApiTests.HttpListener_RoundTripsAndHandlesPortConflictGracefully), () => RunApi(t => t.HttpListener_RoundTripsAndHandlesPortConflictGracefully())),
    (nameof(LocalPurchaseApiTests.HttpApi_PostsOpeningStockListMovementsAndUpdatesProductsStock), () => RunApi(t => t.HttpApi_PostsOpeningStockListMovementsAndUpdatesProductsStock())),
    (nameof(LocalPurchaseApiTests.HttpApi_ConfirmsPurchaseReceiptUpdatesLedgerStockAndHandlesErrors), () => RunApi(t => t.HttpApi_ConfirmsPurchaseReceiptUpdatesLedgerStockAndHandlesErrors())),
    (nameof(LocalPurchaseApiTests.HttpApi_PosCheckoutValidatesStockAppliesFefoHandlesRetryAndUpdatesProductsStock), () => RunApi(t => t.HttpApi_PosCheckoutValidatesStockAppliesFefoHandlesRetryAndUpdatesProductsStock())),
    (nameof(LocalPurchaseApiTests.HttpApi_InventoryBalancesWastageAndAdjustmentsUpdateStocksSafely), () => RunApi(t => t.HttpApi_InventoryBalancesWastageAndAdjustmentsUpdateStocksSafely())),
    (nameof(LocalPurchaseApiTests.HttpApi_PosSalesReturnsListContextPostRetryConflictAndErrors), () => RunApi(t => t.HttpApi_PosSalesReturnsListContextPostRetryConflictAndErrors())),
    (nameof(LocalPurchaseApiTests.HttpApi_OrdersFiltersStatusDetailAndBridgeParity_DoNotMutateStock), () => RunApi(t => t.HttpApi_OrdersFiltersStatusDetailAndBridgeParity_DoNotMutateStock())),
    (nameof(LocalPurchaseApiTests.HttpApi_HeldBillsCrudRepriceConcurrencyAndAtomicCheckout), () => RunApi(t => t.HttpApi_HeldBillsCrudRepriceConcurrencyAndAtomicCheckout())),
    (nameof(LocalPurchaseApiTests.HttpApi_ShiftsOpenMovementsCashVsCardTrackingCloseAndBridgeParity), () => RunApi(t => t.HttpApi_ShiftsOpenMovementsCashVsCardTrackingCloseAndBridgeParity())),
    (nameof(AuthStoreTests.EmptyDatabaseMigration_CreatesSchemaSeedsSixRolesAndRecordsMigration008), () => RunAuth(t => t.EmptyDatabaseMigration_CreatesSchemaSeedsSixRolesAndRecordsMigration008())),
    (nameof(AuthStoreTests.ExistingPopulatedDatabaseMigration_PreservesOperationalRecordsAndAddsNullableAttributionColumns), () => RunAuth(t => t.ExistingPopulatedDatabaseMigration_PreservesOperationalRecordsAndAddsNullableAttributionColumns())),
    (nameof(AuthStoreTests.PasswordHashing_UsesPbkdf2Sha256WithMin310kIterationsRandomSaltAndConstantTimeVerify), () => RunAuth(t => t.PasswordHashing_UsesPbkdf2Sha256WithMin310kIterationsRandomSaltAndConstantTimeVerify())),
    (nameof(AuthStoreTests.Lockout_PersistsFailedAttemptsAcrossDatabaseReopenAndUnlocksAfterDuration), () => RunAuth(t => t.Lockout_PersistsFailedAttemptsAcrossDatabaseReopenAndUnlocksAfterDuration())),
    (nameof(AuthStoreTests.OwnerBootstrapAndRecoveryKey_StoresOnlyHashedKeyVerifiesAndRotatesOnReset), () => RunAuth(t => t.OwnerBootstrapAndRecoveryKey_StoresOnlyHashedKeyVerifiesAndRotatesOnReset())),
    (nameof(AuthStoreTests.LastActiveOwnerProtection_BlocksDeactivationOrDemotionUntilSecondActiveOwnerExists), () => RunAuth(t => t.LastActiveOwnerProtection_BlocksDeactivationOrDemotionUntilSecondActiveOwnerExists())),
    (nameof(AuthStoreTests.RolesAndPermissions_ResolvesLeastPrivilegeAndClearsEffectivePermissionsWhenInactive), () => RunAuth(t => t.RolesAndPermissions_ResolvesLeastPrivilegeAndClearsEffectivePermissionsWhenInactive())),
    (nameof(AuthStoreTests.AuditEvents_PersistsHistoryAndEnforcesAppendOnlyTriggers), () => RunAuth(t => t.AuditEvents_PersistsHistoryAndEnforcesAppendOnlyTriggers())),
    (nameof(SecuritySessionAndAuthTests.SessionCreation_AndLifecycle_EnforcesCredentialsInactiveExpiryLogoutAndInvalidation), () => RunSec(t => t.SessionCreation_AndLifecycle_EnforcesCredentialsInactiveExpiryLogoutAndInvalidation())),
    (nameof(SecuritySessionAndAuthTests.WebViewBridge_EnforcesPermissionsLeastPrivilegeAndBlocksPrivilegeEscalation), () => RunSec(t => t.WebViewBridge_EnforcesPermissionsLeastPrivilegeAndBlocksPrivilegeEscalation())),
    (nameof(SecuritySessionAndAuthTests.HttpApi_EnforcesBearerTokensExpiryLogoutCorsAndRolesWithoutLeakingSecrets), () => RunSec(t => t.HttpApi_EnforcesBearerTokensExpiryLogoutCorsAndRolesWithoutLeakingSecrets())),
    (nameof(SecuritySessionAndAuthTests.SpoofingProtection_AndActorAttribution_PopulatesNativeActorOnSalesReturnsShiftsCashAndPurchases), () => RunSec(t => t.SpoofingProtection_AndActorAttribution_PopulatesNativeActorOnSalesReturnsShiftsCashAndPurchases())),
    (nameof(SecuritySessionAndAuthTests.AuditTrail_RecordsDeniedSensitiveOperationsWithoutLeakingSecretsOrTokens), () => RunSec(t => t.AuditTrail_RecordsDeniedSensitiveOperationsWithoutLeakingSecretsOrTokens())),
    (nameof(SecuritySessionAndAuthTests.AuthStatus_AndOptionalPin_TracksBootstrapLoginAndPinAvailabilitySafely), () => RunSec(t => t.AuthStatus_AndOptionalPin_TracksBootstrapLoginAndPinAvailabilitySafely())),
};

static void RunSale(Action<SaleStoreTests> run)
{
    using var suite = new SaleStoreTests();
    run(suite);
}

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

static void RunSec(Action<SecuritySessionAndAuthTests> run)
{
    using var suite = new SecuritySessionAndAuthTests();
    run(suite);
}

static void RunAuth(Action<AuthStoreTests> run)
{
    using var suite = new AuthStoreTests();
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
