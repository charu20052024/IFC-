using SmartWeighing.Desktop.Tests;

var tests = new (string Name, Action Run)[]
{
    (nameof(DatabaseIntegrityMigrationTests.Migration010And011_RehearseRepresentativeHistoricalDatabase), () => RunIntegrity(t => t.Migration010And011_RehearseRepresentativeHistoricalDatabase())),
    (nameof(DatabaseIntegrityMigrationTests.Migration011_AppliesAtomicallyAndPreserves001Through010), () => RunIntegrity(t => t.Migration011_AppliesAtomicallyAndPreserves001Through010())),
    (nameof(DatabaseIntegrityMigrationTests.Migration011_RollsBackWhen010PreconditionIsMissing), () => RunIntegrity(t => t.Migration011_RollsBackWhen010PreconditionIsMissing())),
    (nameof(DatabaseIntegrityMigrationTests.StockMovements_ProtectAccountingAndDeletionButAllowAttribution), () => RunIntegrity(t => t.StockMovements_ProtectAccountingAndDeletionButAllowAttribution())),
    (nameof(DatabaseIntegrityMigrationTests.PostedSalesProtectAccountingLinesAndPaymentsButAllowAttribution), () => RunIntegrity(t => t.PostedSalesProtectAccountingLinesAndPaymentsButAllowAttribution())),
    (nameof(DatabaseIntegrityMigrationTests.PurchaseDraftEditConfirmCancelAndLineProtectionWork), () => RunIntegrity(t => t.PurchaseDraftEditConfirmCancelAndLineProtectionWork())),
    (nameof(DatabaseIntegrityMigrationTests.HeldBillsPreserveHeldEditingAndCompletionTransitions), () => RunIntegrity(t => t.HeldBillsPreserveHeldEditingAndCompletionTransitions())),
    (nameof(DatabaseIntegrityMigrationTests.ShiftsAndCashMovementsProtectClosedAndHistoricalRecords), () => RunIntegrity(t => t.ShiftsAndCashMovementsProtectClosedAndHistoricalRecords())),
    (nameof(DatabaseIntegrityMigrationTests.ReturnsAndReturnLinesProtectCompletedReturnRecords), () => RunIntegrity(t => t.ReturnsAndReturnLinesProtectCompletedReturnRecords())),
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
    (nameof(PurchaseStoreTests.PostPurchaseReturn_PartialAndFull_ReturnOriginalLotsWithPaiseValuationAndIdempotency), () => RunPurchase(t => t.PostPurchaseReturn_PartialAndFull_ReturnOriginalLotsWithPaiseValuationAndIdempotency())),
    (nameof(PurchaseStoreTests.PostPurchaseReturn_RejectsOverReturnAndMismatchedIdempotencyWithoutStockMutation), () => RunPurchase(t => t.PostPurchaseReturn_RejectsOverReturnAndMismatchedIdempotencyWithoutStockMutation())),
    (nameof(PurchaseStoreTests.PostPurchaseReturn_RejectsDraftAndInsufficientLotWithoutPartialWrites), () => RunPurchase(t => t.PostPurchaseReturn_RejectsDraftAndInsufficientLotWithoutPartialWrites())),
    (nameof(OpeningStockBridgeTests.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently), () => RunOpeningBridge(t => t.Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently())),
    (nameof(OpeningStockBridgeTests.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements), () => RunOpeningBridge(t => t.Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements())),
    (nameof(ProductStoreTests.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero), () => RunProduct(t => t.Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero())),
    (nameof(ProductStoreTests.Migration010_BackfillsMatchingAndJsonOnlyPricesAtomically), () => RunProduct(t => t.Migration010_BackfillsMatchingAndJsonOnlyPricesAtomically())),
    (nameof(ProductStoreTests.Migration010_ConflictAndInvalidPricesRollBack), () => RunProduct(t => t.Migration010_ConflictAndInvalidPricesRollBack())),
    (nameof(ProductStoreTests.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits), () => RunProduct(t => t.ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits())),
    (nameof(ProductStoreTests.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance), () => RunProduct(t => t.ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance())),
    (nameof(ProductStoreTests.ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal), () => RunProduct(t => t.ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal())),
    (nameof(DashboardStoreTests.GetSummary_AggregatesSalesReturnsItemsLowStockMarginAndRecentActivity), () => RunDashboard(t => t.GetSummary_AggregatesSalesReturnsItemsLowStockMarginAndRecentActivity())),
    (nameof(DashboardStoreTests.GetSummary_EmptyBusinessDate_ReturnsZeroesAndUnavailableMargin), () => RunDashboard(t => t.GetSummary_EmptyBusinessDate_ReturnsZeroesAndUnavailableMargin())),
    (nameof(ReportsStoreTests.GetReport_SalesPurchasesReturnsShiftsAndDiscounts_ApplyFiltersAndTotals), () => RunReports(t => t.GetReport_SalesPurchasesReturnsShiftsAndDiscounts_ApplyFiltersAndTotals())),
    (nameof(ReportsStoreTests.GetReport_StockAndExpiry_ComposeOnHandWastageAndReturnWaste), () => RunReports(t => t.GetReport_StockAndExpiry_ComposeOnHandWastageAndReturnWaste())),
    (nameof(ReportsStoreTests.GetReport_ValidatesDatesPaymentAndPermissions_AndDefaultsCurrentMonth), () => RunReports(t => t.GetReport_ValidatesDatesPaymentAndPermissions_AndDefaultsCurrentMonth())),
    (nameof(ReportsStoreTests.GetReport_TruncatesRowsAt2000_ButKeepsWholeFilteredTotals), () => RunReports(t => t.GetReport_TruncatesRowsAt2000_ButKeepsWholeFilteredTotals())),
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
    (nameof(LocalPurchaseApiTests.HttpApi_DashboardReturnsAuthenticatedSummaryAndRejectsMissingBearer), () => RunApi(t => t.HttpApi_DashboardReturnsAuthenticatedSummaryAndRejectsMissingBearer())),
    (nameof(LocalPurchaseApiTests.HttpApi_ReportsReturnsAuthenticatedStockReportAndRejectsMissingBearer), () => RunApi(t => t.HttpApi_ReportsReturnsAuthenticatedStockReportAndRejectsMissingBearer())),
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
    (nameof(CoreFoundationTests.DatabaseOptions_RejectsUncAndNetworkPaths_AndUsesDefaultLocalPath), () => RunCore(t => t.DatabaseOptions_RejectsUncAndNetworkPaths_AndUsesDefaultLocalPath())),
    (nameof(CoreFoundationTests.DatabaseInitializer_IsIdempotent_AndPreservesExistingDataCredentialsAndSequences), () => RunCore(t => t.DatabaseInitializer_IsIdempotent_AndPreservesExistingDataCredentialsAndSequences())),
    (nameof(CoreFoundationTests.SqliteDatabase_Write_UsesImmediateTransactions_AndRollsBackCleanly), () => RunCore(t => t.SqliteDatabase_Write_UsesImmediateTransactions_AndRollsBackCleanly())),
    (nameof(CoreFoundationTests.ProductStore_ConcurrentReadsWritesAndCheckConflicts_AreThreadSafe), () => RunCore(t => t.ProductStore_ConcurrentReadsWritesAndCheckConflicts_AreThreadSafe())),
    (nameof(CoreFoundationTests.SqliteDatabase_BackupTo_PreservesActiveWalDataAndRestoresCleanly), () => RunCore(t => t.SqliteDatabase_BackupTo_PreservesActiveWalDataAndRestoresCleanly())),
    (nameof(ServerHostTests.Server_FailsFast_WhenProductionDatabaseMissingOrInvalid_AndRejectsNonLoopbackPlainHttp), () => RunServer(t => t.Server_FailsFast_WhenProductionDatabaseMissingOrInvalid_AndRejectsNonLoopbackPlainHttp())),
    (nameof(ServerHostTests.Server_HealthReportsStandaloneServer_AndPreservesExistingDbOwnerAndSequences), () => RunServer(t => t.Server_HealthReportsStandaloneServer_AndPreservesExistingDbOwnerAndSequences())),
    (nameof(ServerHostTests.Server_EnforcesHostOriginRecoveryAndNativeWpfRequestsWithoutOrigin), () => RunServer(t => t.Server_EnforcesHostOriginRecoveryAndNativeWpfRequestsWithoutOrigin())),
    (nameof(ServerHostTests.Server_ProductCrudAndConcurrentCheckout_EnforcePermissionsAndFefoStock), () => RunServer(t => t.Server_ProductCrudAndConcurrentCheckout_EnforcePermissionsAndFefoStock())),
    (nameof(ServerHostTests.Server_HttpsKestrelBinding_WorksWithPfxCertificateAndEnvPassword), () => RunServer(t => t.Server_HttpsKestrelBinding_WorksWithPfxCertificateAndEnvPassword())),
    (nameof(RemoteLanIntegrationTests.RemoteHttps_TwoTerminalsShareDataAndSurviveServerRestart), () => RunRemoteLan(t => t.RemoteHttps_TwoTerminalsShareDataAndSurviveServerRestart())),
    (nameof(MultiTerminalFoundationTests.Migration009_WithFkEnabled_PreservesHistoricalShifts_EnforcesTriggersAndRollsBackAtomically), () => RunMultiTerm(t => t.Migration009_WithFkEnabled_PreservesHistoricalShifts_EnforcesTriggersAndRollsBackAtomically())),
    (nameof(MultiTerminalFoundationTests.CliEnrollment_UsesOwnerAuthAndLockout_UpgradesLegacyPos01_AndRateLimiterProtectsAgainstSpoofing), () => RunMultiTerm(t => t.CliEnrollment_UsesOwnerAuthAndLockout_UpgradesLegacyPos01_AndRateLimiterProtectsAgainstSpoofing())),
    (nameof(MultiTerminalFoundationTests.Server_TerminalAuth_EnforcesSessionBinding_Revocation_Rotation_AndRateLimiting), () => RunMultiTerm(t => t.Server_TerminalAuth_EnforcesSessionBinding_Revocation_Rotation_AndRateLimiting())),
    (nameof(MultiTerminalFoundationTests.Server_MultiTerminalOperations_SupportIndependentShifts_SharedInvoices_VersionConcurrency_AndIdempotency), () => RunMultiTerm(t => t.Server_MultiTerminalOperations_SupportIndependentShifts_SharedInvoices_VersionConcurrency_AndIdempotency())),
    (nameof(MultiTerminalFoundationTests.SecurityHardening_EnforcesNonLoopbackFlags_AuthEndpointsTerminalBinding_AndDeleteCancelVersioning), () => RunMultiTerm(t => t.SecurityHardening_EnforcesNonLoopbackFlags_AuthEndpointsTerminalBinding_AndDeleteCancelVersioning())),
    (nameof(RemoteClientFoundationTests.DpapiTerminalSecretStore_RoundTripsOnWindows_AndNeverWritesPlaintextToDisk), () => RunRemoteFoundation(t => t.DpapiTerminalSecretStore_RoundTripsOnWindows_AndNeverWritesPlaintextToDisk())),
    (nameof(RemoteClientFoundationTests.DpapiTerminalSecretStore_HandlesMissingCorruptMismatchedAndEmptyCredentialsSafely), () => RunRemoteFoundation(t => t.DpapiTerminalSecretStore_HandlesMissingCorruptMismatchedAndEmptyCredentialsSafely())),
    (nameof(RemoteClientFoundationTests.RemoteClientConfig_ValidatesUrlsCertificatePinAndRejectsSecretsInConfig), () => RunRemoteFoundation(t => t.RemoteClientConfig_ValidatesUrlsCertificatePinAndRejectsSecretsInConfig())),
    (nameof(RemoteClientFoundationTests.RemoteTerminalProvisioner_StoresOnlyValidatedConfigAndDpapiProtectedSecret), () => RunRemoteFoundation(t => t.RemoteTerminalProvisioner_StoresOnlyValidatedConfigAndDpapiProtectedSecret())),
    (nameof(RemoteClientFoundationTests.RemoteTerminalProvisioner_RejectsMalformedTrustAndMissingSecretBeforeWriting), () => RunRemoteFoundation(t => t.RemoteTerminalProvisioner_RejectsMalformedTrustAndMissingSecretBeforeWriting())),
    (nameof(RemoteClientFoundationTests.RemoteClientConfig_LoadRequiredRejectsMalformedJsonAndNestedSecretProperties), () => RunRemoteFoundation(t => t.RemoteClientConfig_LoadRequiredRejectsMalformedJsonAndNestedSecretProperties())),
    (nameof(RemoteClientFoundationTests.RemoteTerminalProvisioner_DpapiStoreFailureDoesNotWriteConfiguration), () => RunRemoteFoundation(t => t.RemoteTerminalProvisioner_DpapiStoreFailureDoesNotWriteConfiguration())),
    (nameof(RemoteClientFoundationTests.DesktopBridgeRouter_ImplementsIBridgeRouter_PreservingLocalDispatchAsyncContract), () => RunRemoteFoundation(t => t.DesktopBridgeRouter_ImplementsIBridgeRouter_PreservingLocalDispatchAsyncContract())),
    (nameof(DesktopModeTests.OperatingMode_RequiresExplicitRemoteAndDefaultsToLocal), () => RunDesktopMode(t => t.OperatingMode_RequiresExplicitRemoteAndDefaultsToLocal())),
    (nameof(DesktopModeTests.LegacyHost_IsNotWiredToCurrentFrontendOrSmartWeighingAuth), () => RunDesktopMode(t => t.LegacyHost_IsNotWiredToCurrentFrontendOrSmartWeighingAuth())),
    (nameof(DesktopModeTests.LocalPurchaseApiPolicy_IsRestrictedToDebugBuilds), () => RunDesktopMode(t => t.LocalPurchaseApiPolicy_IsRestrictedToDebugBuilds())),
    (nameof(DesktopModeTests.LocalMode_InitializesAndDispatchesThroughTheExistingLocalRouter), () => RunDesktopMode(t => t.LocalMode_InitializesAndDispatchesThroughTheExistingLocalRouter())),
    (nameof(DesktopModeTests.RemoteMode_UsesRemoteRouterAndDoesNotRunLocalInitializationOrLoopbackApi), () => RunDesktopMode(t => t.RemoteMode_UsesRemoteRouterAndDoesNotRunLocalInitializationOrLoopbackApi())),
    (nameof(DesktopModeTests.RemoteMode_InvalidConfigurationFailsClosedWithoutLocalFallback), () => RunDesktopMode(t => t.RemoteMode_InvalidConfigurationFailsClosedWithoutLocalFallback())),
    (nameof(DesktopModeTests.RemoteMode_MissingSecretFailsClosedWithoutLocalFallback), () => RunDesktopMode(t => t.RemoteMode_MissingSecretFailsClosedWithoutLocalFallback())),
    (nameof(DesktopModeTests.RemoteMode_ServerUnavailableDoesNotFallBackToLocalRouter), () => RunDesktopMode(t => t.RemoteMode_ServerUnavailableDoesNotFallBackToLocalRouter())),
    (nameof(DesktopModeTests.BridgeRouting_KeepsHardwareMessagesLocalAndBusinessMessagesOnSelectedRouter), () => RunDesktopMode(t => t.BridgeRouting_KeepsHardwareMessagesLocalAndBusinessMessagesOnSelectedRouter())),
    (nameof(DesktopModeTests.BridgeRouting_DashboardUsesSelectedRouterInLocalAndRemoteModes), () => RunDesktopMode(t => t.BridgeRouting_DashboardUsesSelectedRouterInLocalAndRemoteModes())),
    (nameof(DesktopModeTests.DashboardPermissionMapping_AllowsReadPermissionUnionAndRejectsUnknownPermission), () => RunDesktopMode(t => t.DashboardPermissionMapping_AllowsReadPermissionUnionAndRejectsUnknownPermission())),
    (nameof(DesktopModeTests.RemoteMode_LogoutClearsSessionAndShutdownDisposesRemoteClient), () => RunDesktopMode(t => t.RemoteMode_LogoutClearsSessionAndShutdownDisposesRemoteClient())),
    (nameof(DesktopModeTests.RemoteStartup_AllowsUnauthenticatedLoginAndOwnerBootstrapStates), () => RunDesktopMode(t => t.RemoteStartup_AllowsUnauthenticatedLoginAndOwnerBootstrapStates())),
    (nameof(DesktopModeTests.WindowShutdown_CancelsInflightDispatchAndRejectsLateCallbacks), () => RunDesktopModeAsync(t => t.WindowShutdown_CancelsInflightDispatchAndRejectsLateCallbacks())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_RejectsPinnedCertificateWithHostnameMismatch), () => RunRemoteApiBridge(t => t.RemoteApiClient_RejectsPinnedCertificateWithHostnameMismatch())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_RejectsPinnedExpiredCertificate), () => RunRemoteApiBridge(t => t.RemoteApiClient_RejectsPinnedExpiredCertificate())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_RejectsPinnedNotYetValidCertificate), () => RunRemoteApiBridge(t => t.RemoteApiClient_RejectsPinnedNotYetValidCertificate())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_SystemCaModeRejectsUntrustedSelfSignedCertificate), () => RunRemoteApiBridge(t => t.RemoteApiClient_SystemCaModeRejectsUntrustedSelfSignedCertificate())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_StaleUnauthorizedResponseCannotClearNewerToken), () => RunRemoteApiBridge(t => t.RemoteApiClient_StaleUnauthorizedResponseCannotClearNewerToken())),
    (nameof(RemoteApiAndBridgeTests.RemoteBridgeRouter_AuthStatusUnauthenticatedClearsStaleToken), () => RunRemoteApiBridge(t => t.RemoteBridgeRouter_AuthStatusUnauthenticatedClearsStaleToken())),
    (nameof(RemoteApiAndBridgeTests.RemoteBridgeRouter_AuthStatusTemporaryFailurePreservesToken), () => RunRemoteApiBridge(t => t.RemoteBridgeRouter_AuthStatusTemporaryFailurePreservesToken())),
    (nameof(RemoteApiAndBridgeTests.RemoteApiClient_EnforcesTlsPin_DisplayCodeHeaders_SessionClearing_AndUnavailableTimeout), () => RunRemoteApiBridge(t => t.RemoteApiClient_EnforcesTlsPin_DisplayCodeHeaders_SessionClearing_AndUnavailableTimeout())),
    (nameof(RemoteApiAndBridgeTests.RemoteBridgeRouter_MapsAllDomains_EnforcesVersioning_Idempotency_AndPreservesBridgeShapes), () => RunRemoteApiBridge(t => t.RemoteBridgeRouter_MapsAllDomains_EnforcesVersioning_Idempotency_AndPreservesBridgeShapes())),
};

static void RunSale(Action<SaleStoreTests> run)
{
    using var suite = new SaleStoreTests();
    run(suite);
}

static void RunIntegrity(Action<DatabaseIntegrityMigrationTests> run)
{
    using var suite = new DatabaseIntegrityMigrationTests();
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

static void RunDashboard(Action<DashboardStoreTests> run)
{
    using var suite = new DashboardStoreTests();
    run(suite);
}

static void RunReports(Action<ReportsStoreTests> run)
{
    using var suite = new ReportsStoreTests();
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

static void RunCore(Action<CoreFoundationTests> run)
{
    using var suite = new CoreFoundationTests();
    run(suite);
}

static void RunServer(Action<ServerHostTests> run)
{
    using var suite = new ServerHostTests();
    run(suite);
}

static void RunMultiTerm(Action<MultiTerminalFoundationTests> run)
{
    using var suite = new MultiTerminalFoundationTests();
    run(suite);
}

static void RunRemoteFoundation(Action<RemoteClientFoundationTests> run)
{
    using var suite = new RemoteClientFoundationTests();
    run(suite);
}

static void RunDesktopMode(Action<DesktopModeTests> run)
{
    using var suite = new DesktopModeTests();
    run(suite);
}

static void RunDesktopModeAsync(Func<DesktopModeTests, Task> run)
{
    using var suite = new DesktopModeTests();
    run(suite).GetAwaiter().GetResult();
}

static void RunRemoteApiBridge(Action<RemoteApiAndBridgeTests> run)
{
    using var suite = new RemoteApiAndBridgeTests();
    run(suite);
}

static void RunRemoteLan(Action<RemoteLanIntegrationTests> run)
{
    using var suite = new RemoteLanIntegrationTests();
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
