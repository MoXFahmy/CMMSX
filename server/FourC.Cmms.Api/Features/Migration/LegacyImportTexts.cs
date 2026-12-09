namespace FourC.Cmms.Api.Features;

/// <summary>
/// The console's words for 4CSQL imports (0.29.7). English only: the console is English. Texts with {0} and {1} take their values
/// through <see cref="string.Format(string, object[])"/>. Kept in one place so the endpoints, the import machine and the tests agree.
/// </summary>
public static class LegacyImportTexts
{
    public const string ChooseBackup = "Choose a SQL Server backup (.bak) of up to 15 GB.";
    public const string CheckFirst = "Check this backup first.";
    public const string NotWritable = "This client is read-only or suspended, so nothing can be imported.";
    public const string AlreadyLive = "This client is live, so 4CSQL imports are closed.";
    public const string HasWorkData = "This client already holds work data, so a 4CSQL import can't start here. Use a new organization.";
    /// <summary>{0} = the GB the import needs, {1} = the GB left under the limit; one decimal each.</summary>
    public const string NoRoom = "This import needs about {0} GB; the database has {1} GB left under its limit.";
    public const string AlreadyQueued = "A check or import is already waiting or running for this client.";
    public const string NotABackup = "This file isn't a SQL Server backup.";
    public const string Not4Csql = "This backup doesn't look like a 4CSQL database.";
    /// <summary>{0} = what SQL Server said.</summary>
    public const string RestoreFailed = "SQL Server couldn't open this backup: {0}";
    /// <summary>A report warning: {0} = how many backups the file holds, {1} = when the restored one was taken (yyyy-MM-dd HH:mm, SQL Server's clock).</summary>
    public const string SeveralBackups = "This backup file holds {0} backups; the newest (taken {1}) was used.";
    /// <summary>As <see cref="SeveralBackups"/> when {2} differential or log backups follow the newest full one in the file (they aren't applied).</summary>
    public const string SeveralBackupsLaterLeftOut =
        "This backup file holds {0} backups; the newest full backup (taken {1}) was used. Differential or log backups after it in the file were not applied ({2}): send a full backup taken after the last change.";
    public const string TooLong = "This run took longer than 8 hours and was stopped. Whatever was saved stays; run the import again to finish it.";
    public const string MachineSilent = "The import machine stopped answering. Whatever was saved stays; run the import again to finish it.";
    public const string MachineNoStart = "The import machine didn't start. Try again.";
    /// <summary>{0} = what went wrong, in the error's own words (the console only; the log gets the error's type).</summary>
    public const string MachineError = "The import machine hit an error: {0}";
    public const string NotInSetup = "This client isn't being set up.";
    public const string WaitForImport = "Wait for the running import to finish first.";
    /// <summary>A client's delete while one of its checks or imports is waiting or running (a waiting one could wait all day).</summary>
    public const string StopBeforeDelete = "Stop this client's check or import first.";
    /// <summary>Added to <see cref="MachineNoStart"/> when the start says why: {0} = ECS's own words, or the setting that is missing (neither names client data).</summary>
    public const string NoStartReason = "Reason: {0}";
    public const string WrongSize = "The uploaded file isn't the size that was announced, so it was discarded. Upload it again.";
    public const string UploadIncomplete = "The upload couldn't be finished: a part is missing or changed. Send the file again.";
    public const string BackupNotFound = "This client has no such backup.";
    public const string JobNotFound = "This client has no such check or import.";
    public const string JobEnded = "This check or import has already ended.";

    // ---- The live link (0.45.0). D12: the machine maps every failure to open or probe the link to one of these, never to the error's own words. ----
    public const string LinkUnreachable = "The 4CSQL server didn't answer. Check the network path and that SQL Server is running.";
    /// <summary>SQL error 18456.</summary>
    public const string LinkLoginFailed = "4CSQL refused the login. Check the login and password saved in the link.";
    public const string LinkTls = "The 4CSQL server's SQL Server can't make an encrypted connection with TLS 1.2. Update SQL Server on that server first.";
    public const string LinkCanWrite = "This login can change the 4CSQL database. Use a login that can only read (db_datareader).";
    public const string LinkGone = "The live link was removed.";
    /// <summary>The secrets store failed to give the link's details back (M9-5); what it said stays in the server log.</summary>
    public const string LinkUnreadable = "The link's saved details couldn't be read. Save the link again.";
    // The link's own routes.
    public const string NeedsPractice = "Only a practice copy can use another client's link.";
    public const string NoOwnLink = "That client has no live link of its own.";
    public const string StopShadowFirst = "Stop shadow sync first.";
    /// <summary>A save during shadow sync that points the link at another server, port or database (R35); a new login or password is fine.</summary>
    public const string ShadowSameTarget = "While shadow sync is on, the link can take a new login or password, not another server or database. Stop shadow sync first.";
    public const string UseSyncNow = "Use Sync now.";
    public const string NoLink = "Save the live link first.";
    public const string NotShadow = "Shadow sync is off for this client.";
    /// <summary>Start shadow sync on a practice copy (D2, D20).</summary>
    public const string PracticeNoShadow = "A practice copy can't run shadow sync.";
    public const string ShadowAlready = "Shadow sync is already on for this client.";
    /// <summary>D5: an import from the link needs a check of it that passed since the link was last saved.</summary>
    public const string LinkNotChecked = "Check the data from the live link first.";
    public const string LinkFromSelf = "Choose another client's link.";
    public const string LinkChangedMeanwhile = "The link was changed at the same moment. Try again.";
    public const string EnterServer = "Enter the 4CSQL server's address (up to 253 characters).";
    public const string EnterPort = "Enter the port, from 1 to 65535 (1433 when it isn't changed).";
    public const string EnterDatabase = "Enter the database's name (up to 128 characters).";
    public const string EnterLogin = "Enter the login (up to 128 characters).";
    public const string EnterPassword = "Enter the password (up to 128 characters).";
    /// <summary>The console's Excel import for a client in shadow sync (0.45.0): its data comes only from 4CSQL.</summary>
    public const string ShadowNoExcel = "This client is in shadow sync: its data comes only from 4CSQL. Add the missing data in 4CSQL; it arrives with the next sync.";
}
