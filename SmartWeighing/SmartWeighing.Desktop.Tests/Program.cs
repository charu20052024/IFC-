using SmartWeighing.Desktop.Tests;

var tests = new (string Name, Action<PurchaseStoreTests> Run)[]
{
    (nameof(PurchaseStoreTests.SharedDatabase_CreatesExpectedSchemaAndMigrations_WithoutStockTables), t => t.SharedDatabase_CreatesExpectedSchemaAndMigrations_WithoutStockTables()),
    (nameof(PurchaseStoreTests.SaveSupplier_PersistsAndEnforcesUniqueCode), t => t.SaveSupplier_PersistsAndEnforcesUniqueCode()),
    (nameof(PurchaseStoreTests.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen), t => t.SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen()),
    (nameof(PurchaseStoreTests.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax), t => t.SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax()),
    (nameof(PurchaseStoreTests.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction), t => t.SaveDraft_RejectsInvalidInputsAndRollsBackTransaction()),
    (nameof(PurchaseStoreTests.CancelDraft_MarksCancelledAndBlocksFurtherEdits), t => t.CancelDraft_MarksCancelledAndBlocksFurtherEdits()),
};

var passed = 0;
var failed = 0;

foreach (var (name, run) in tests)
{
    using var suite = new PurchaseStoreTests();
    try
    {
        run(suite);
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
