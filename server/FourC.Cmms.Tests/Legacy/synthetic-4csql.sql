-- A small, made-up 4CSQL database for the importer's tests (0.29.7). No customer data.
-- It has every table and column the importer reads (server/FourC.Cmms.Migration/Legacy.cs), with 4CSQL 6.108's names and
-- types, so none of its queries is skipped. Run as one batch on an empty database (Synthetic4Csql.CreateAsync).
SET NOCOUNT ON;

-- ---------- Schema ----------
CREATE TABLE patchinfo (id int NOT NULL, version nvarchar(250) NULL);
CREATE TABLE site (SiteCode nvarchar(10) NOT NULL, Sitename nvarchar(500) NULL);
CREATE TABLE department (DepartmentNo nvarchar(50) NOT NULL, DepartmentDescription ntext NULL, SiteCode nvarchar(50) NULL, Active bit NULL,
    Latitude nvarchar(200) NULL, Longitude nvarchar(200) NULL);
CREATE TABLE location (LocationNo nvarchar(50) NOT NULL, LocationDescription nvarchar(max) NULL, NotetoTech nvarchar(max) NULL, DeptNo nvarchar(50) NULL,
    LocCriticality nvarchar(15) NULL, SiteCode nvarchar(10) NULL);
CREATE TABLE assetcategories (AssetCatCode nvarchar(50) NOT NULL, AssetCategory nvarchar(255) NULL);
CREATE TABLE assetstatus (AssetStatusID int NOT NULL, AssetStatusDesc nvarchar(max) NULL);
CREATE TABLE warrantycontract (Warranty_contractID int NOT NULL, Warranty_contract nvarchar(50) NULL);
CREATE TABLE assets (
    AssetNumber nvarchar(50) NOT NULL, AssetDescription nvarchar(max) NULL, LocationNo nvarchar(50) NULL, AssetCatCode nvarchar(255) NULL, Status int NULL,
    ModelNumber nvarchar(255) NULL, SerialNumber nvarchar(255) NULL, DateAcquired datetime NULL, DateSold datetime NULL, DataDisposed datetime NULL,
    PurchasePrice float NULL, Price float NULL, SalvageValue float NULL, CurrentValue float NULL, Comments nvarchar(max) NULL, Warranty_Contract int NULL,
    Warranty_ContractExpiry datetime NULL, Warranty_ContractNotes nvarchar(4000) NULL, DepartmentNo nvarchar(50) NULL, Criticality nvarchar(50) NULL,
    NotesToTech nvarchar(max) NULL, EstLife float NULL, Manufacturer nvarchar(max) NULL, SiteCode nvarchar(10) NULL, OpNo nvarchar(20) NULL,
    DowntimeCostPerHour decimal(18,2) NOT NULL,
    NameplateInfo1 nvarchar(max) NULL, NameplateInfo2 nvarchar(max) NULL, NameplateInfo3 nvarchar(max) NULL, NameplateInfo4 nvarchar(max) NULL,
    NameplateInfo5 nvarchar(max) NULL, NameplateInfo6 nvarchar(max) NULL, NameplateInfo7 nvarchar(max) NULL, NameplateInfo8 nvarchar(max) NULL,
    NameplateInfo9 nvarchar(max) NULL, NameplateInfo10 nvarchar(max) NULL, NameplateInfo11 nvarchar(max) NULL, NameplateInfo12 nvarchar(max) NULL,
    NameplateInfo13 nvarchar(max) NULL, NameplateInfo14 nvarchar(max) NULL, NameplateInfo15 nvarchar(max) NULL, NameplateInfo16 nvarchar(max) NULL,
    NameplateInfo17 nvarchar(max) NULL, NameplateInfo18 nvarchar(max) NULL, NameplateInfo19 nvarchar(max) NULL, NameplateInfo20 nvarchar(max) NULL,
    NameplateInfo21 nvarchar(max) NULL, NameplateInfo22 nvarchar(max) NULL, NameplateInfo23 nvarchar(max) NULL, NameplateInfo24 nvarchar(max) NULL,
    NameplateInfo25 nvarchar(max) NULL, NameplateInfo26 nvarchar(max) NULL, NameplateInfo27 nvarchar(max) NULL, NameplateInfo28 nvarchar(max) NULL,
    NameplateInfo29 nvarchar(max) NULL, NameplateInfo30 nvarchar(max) NULL);
CREATE TABLE sibling (AssetNo nvarchar(50) NOT NULL, Sibling nvarchar(50) NOT NULL);
CREATE TABLE assetstransfer (TransferId bigint NOT NULL, AssetNo nvarchar(50) NULL, TransferType nvarchar(50) NULL, LocationNo nvarchar(50) NULL,
    SiteCode nvarchar(10) NULL, Remarks nvarchar(4000) NULL, TransferDate smalldatetime NULL);
CREATE TABLE relable (OriginalText nvarchar(50) NOT NULL, ModifiedText nvarchar(50) NOT NULL);
CREATE TABLE ObjectCaptions (FormName nvarchar(50) NULL, ObjectName nvarchar(200) NULL, L1 nvarchar(500) NULL);

CREATE TABLE worktype (WorkTypeID int NOT NULL, WorkTypeDescription nvarchar(50) NULL);
CREATE TABLE workpriority (WorkPriorityID int NOT NULL, WorkPriority nvarchar(50) NULL);
CREATE TABLE workstatus (WorkStatusID int NOT NULL, WorkStatus nvarchar(50) NULL);
CREATE TABLE workrequeststatus (Statusid int NOT NULL, Description nvarchar(4000) NULL);
CREATE TABLE worktrade (WorkTradeID int NOT NULL, WorkTrade nvarchar(50) NULL);
CREATE TABLE failurecause (FailureCauseCode nvarchar(50) NOT NULL, FailureCauseDescription nvarchar(max) NULL, IsActive bit NOT NULL);
CREATE TABLE employees (EmployeeNO nvarchar(50) NOT NULL, FirstName nvarchar(100) NULL, Positions nvarchar(100) NULL, Email nvarchar(50) NULL,
    HandPhone nvarchar(50) NULL, WorkPhone nvarchar(30) NULL, HourlySalary float NULL, OverTime1 float NULL, WorkTrade int NULL, SiteCode nvarchar(10) NULL,
    IsInternal bit NULL, Central int NULL);
CREATE TABLE worequest (RequestNo nvarchar(20) NOT NULL, SiteCode nvarchar(10) NULL, RequestStatus int NULL, ReceivedDate datetime NULL,
    ProblemDesc nvarchar(max) NULL, RequiredDate datetime NULL, WorkType int NULL, WorkPriority int NULL, EmployeeNo nvarchar(50) NULL, AssetNo nvarchar(50) NULL,
    WorkorderNo nvarchar(20) NULL, Remarks nvarchar(4000) NULL, LocationNo nvarchar(50) NULL, requestby nvarchar(255) NULL, telno nvarchar(255) NULL);
CREATE TABLE workorders (WorkorderNo nvarchar(20) NOT NULL, RequestorNo nvarchar(50) NULL, EmployeeNo nvarchar(30) NULL, AssetNo nvarchar(50) NULL,
    LocationNo nvarchar(50) NULL, ProblemDescription nvarchar(max) NULL, DateReceived datetime NULL, EstDateStart datetime NULL, ActDateStart datetime NULL,
    ActDateEnd datetime NULL, DateRequired datetime NULL, EstDuration float NULL, ActionTaken nvarchar(max) NULL, FailureCauseCode nvarchar(30) NULL,
    WorkType int NULL, CauseDescription nvarchar(max) NULL, PreventionTaken nvarchar(max) NULL, WorkStatus int NULL, WorkPriority int NULL, WOTrade int NULL,
    SiteCode nvarchar(10) NULL, DownTime float NULL, Notes nvarchar(max) NULL, requestby nvarchar(255) NULL, PMNo nvarchar(50) NULL, TaskNo nvarchar(50) NULL,
    PMTarStartDate datetime NULL);
CREATE TABLE assigntoworkorder (EmployeeNo nvarchar(50) NOT NULL, WorkorderNo nvarchar(20) NOT NULL);
CREATE TABLE workorderlabor (WorkorderLaborID bigint NOT NULL, WorkorderNo nvarchar(50) NULL, EmployeeNo nvarchar(50) NULL, Comment nvarchar(max) NULL,
    SalaryHours float NULL, OverTime1 float NULL, OverTime2 float NULL, OverTime3 float NULL, OverTime4 float NULL, StartDate datetime NULL, LogDate datetime NULL,
    TotHour float NULL, TotCost float NULL);
CREATE TABLE direct (DirectID bigint NOT NULL, StockDesc nvarchar(4000) NULL, Date datetime NULL, PRNo nvarchar(50) NULL, WONo nvarchar(20) NULL,
    Qty float NULL, Price float NULL, supplier nvarchar(50) NULL, invoicenumber nvarchar(50) NULL);
CREATE TABLE WOStatusAudit (ID nvarchar(10) NOT NULL, WONo nvarchar(50) NULL, WOStatus int NULL, DT smalldatetime NULL, EmpNo nvarchar(50) NULL);
CREATE TABLE jobtask (AutoId bigint NOT NULL, SeqId float NULL, Details nvarchar(4000) NULL, Remarks nvarchar(4000) NULL, WoNo nvarchar(20) NULL);

CREATE TABLE pmchecklist (ChecklistNo nvarchar(50) NOT NULL, CheckListName nvarchar(max) NULL, EstimatedLaborHours float NULL, Tasks nvarchar(max) NULL,
    Active smallint NOT NULL);
CREATE TABLE checklistelements (ElementId bigint NOT NULL, ChecklistNo nvarchar(50) NULL, SeqNo bigint NULL, TaskDesc nvarchar(4000) NULL);
CREATE TABLE checklistInv (ChecklistNo nvarchar(50) NOT NULL, PartNo nvarchar(255) NOT NULL, Qty float NULL);
CREATE TABLE pmschedule (PMNo nvarchar(50) NOT NULL, PMName ntext NULL, AssetNo nvarchar(50) NULL, PhyLocationNo nvarchar(50) NULL, ChecklistNo nvarchar(50) NULL,
    PeriodDays int NULL, FreqUnits int NULL, Frequency int NULL, StartDate datetime NULL, TargetStartDate datetime NULL, NextDate datetime NULL,
    TypePMgen nvarchar(50) NULL, TypePM nvarchar(50) NULL, PMCounter int NULL, PMActive int NULL, PMWOTrade nvarchar(50) NULL, WeekofMonth int NULL,
    DayofWeek int NULL, SiteCode varchar(10) NULL, workpriority int NULL, SectionNo nvarchar(50) NULL, IsMultipleAsset bit NULL);
CREATE TABLE PMScheduleAssets (PMNo nvarchar(50) NOT NULL, SeqNo int NULL, AssetNo nvarchar(50) NOT NULL);
CREATE TABLE multiplepm (MPMNo nvarchar(50) NULL, MTaskNo nvarchar(50) NULL, MTaskSeq int NULL);
CREATE TABLE pmmeters (MeterNo nvarchar(50) NOT NULL, MeterDescription nvarchar(max) NULL, AssetNo nvarchar(50) NULL, MeterType nvarchar(50) NULL,
    Lowerlimit float NULL, UpperLimit float NULL, LastPMreading float NULL, PMLowTaskNo nvarchar(50) NULL, PMUppTaskNo nvarchar(50) NULL,
    PMIncTaskNo nvarchar(50) NULL, Units nvarchar(50) NULL, IncFreq float NULL, IncPMDue float NULL, FreqUnits int NULL, Frequency int NULL,
    NextDate datetime NULL, PMCounter int NULL, PMActive int NULL, PMWOTrade nvarchar(50) NULL, TimeBased int NULL, PMType int NULL,
    SiteCode varchar(10) NULL, max_daily_reading decimal(10,2) NULL);
CREATE TABLE readings (ReadingID bigint NOT NULL, Date datetime NULL, MeterNo nvarchar(50) NULL, Reading float NULL);
CREATE TABLE workorderelements (Woelementid bigint NOT NULL, SeqNo bigint NULL, TaskDesc nvarchar(4000) NULL, WorkorderNo nvarchar(20) NULL,
    Remarks nvarchar(4000) NULL, assetno nvarchar(50) NULL, readings nvarchar(4000) NULL, findings nvarchar(4000) NULL, AssetSeqNo int NULL);

CREATE TABLE substore (SubStoreCode nvarchar(10) NOT NULL, SubStoreDesc nvarchar(max) NULL, SiteCode nvarchar(10) NOT NULL, isDefault int NULL);
CREATE TABLE stockcode (StockNo nvarchar(255) NOT NULL, StockDescription nvarchar(4000) NULL, UOM nvarchar(255) NULL, AttrGroup nvarchar(255) NULL,
    Status nvarchar(1) NULL, Location nvarchar(50) NULL, Price2 float NULL, Notes nvarchar(max) NULL, SiteCode nvarchar(10) NULL, LeadTime int NULL,
    AvgPrice float NULL, StockBalance float NULL, MinLevel float NULL, MaxLevel float NULL, Specification nvarchar(max) NULL, Manufacturer nvarchar(500) NULL,
    SAPNo nvarchar(50) NULL, BarcodeId nvarchar(50) NULL, Criticality smallint NULL, ShelfItem smallint NULL, allow_negative_value bit NULL,
    supplier_no nvarchar(50) NULL);
CREATE TABLE stockcode_levels (stock_no nvarchar(255) NOT NULL, sub_store_code nvarchar(10) NOT NULL, max_level float NULL, re_order_level float NULL,
    min_level float NULL, location int NULL, reorder_qty float NULL);
CREATE TABLE stock_alternative (StockCode nvarchar(255) NULL, AlternativePart nvarchar(255) NULL);
CREATE TABLE stock_code_supplier (stock_no nvarchar(255) NOT NULL, supplier_no nvarchar(50) NOT NULL);
CREATE TABLE suppliers (SupplierNo nvarchar(50) NOT NULL, SupplierName nvarchar(50) NULL, ContactName nvarchar(50) NULL, Address ntext NULL,
    City nvarchar(100) NULL, PostalCode nvarchar(20) NULL, StateOrProvince nvarchar(20) NULL, Country nvarchar(50) NULL, PhoneNumber nvarchar(30) NULL,
    FaxNumber nvarchar(30) NULL, Services ntext NULL, AccountNo nvarchar(50) NULL, Active smallint NULL, EmailAddress nvarchar(250) NULL);
CREATE TABLE receive (ReceiveID bigint NOT NULL, Stockcode nvarchar(255) NULL, Date datetime NULL, MRNNo nvarchar(50) NULL, Vendor nvarchar(200) NULL,
    QtyRec decimal(18,2) NULL, PONo nvarchar(50) NULL, Price1 decimal(18,3) NULL, SiteCode nvarchar(10) NULL, SubStoreCode nvarchar(10) NULL,
    BatchNo nvarchar(30) NULL, BatchExpiryDate smalldatetime NULL, Comments nvarchar(4000) NULL, FromSubStore nvarchar(10) NULL, Transfer smallint NULL,
    CreatedDate datetime NULL);
CREATE TABLE issue (IssueID bigint NOT NULL, StockNo nvarchar(255) NULL, DateIssue datetime NULL, IWTNo nvarchar(255) NULL, QtyIssue float NULL,
    WONo nvarchar(50) NULL, Price3 float NULL, SiteCode nvarchar(10) NULL, SubStoreCode nvarchar(10) NULL, BatchNo nvarchar(30) NULL,
    ToSubStoreCode nvarchar(10) NULL, Transfer smallint NULL, Comments nvarchar(2000) NULL, CreatedByEmpNo nvarchar(50) NULL);
CREATE TABLE [return] (ReturnID bigint NOT NULL, StockNo nvarchar(255) NULL, IWTNo nvarchar(20) NULL, Qty float NULL, Date datetime NULL,
    Person nvarchar(50) NULL, Comment nvarchar(250) NULL, WONo nvarchar(50) NULL, SiteCode nvarchar(10) NULL, RetPrice float NULL,
    SubStoreCode nvarchar(10) NULL, BatchNo nvarchar(30) NULL);
CREATE TABLE adjustment (AdjustmentID bigint NOT NULL, StockNo nvarchar(255) NULL, Date datetime NULL, Person nvarchar(50) NULL, QtyAdj decimal(22,4) NULL,
    Comment nvarchar(max) NULL, Price4 float NULL, SiteCode nvarchar(10) NULL, SubStoreCode nvarchar(10) NULL, BatchNo nvarchar(30) NULL);
CREATE TABLE purchase_req_master (pr_no nvarchar(20) NOT NULL, pr_date datetime NULL, order_date datetime NULL, status_id int NULL, auth_status int NULL,
    order_by nvarchar(50) NULL, req_by nvarchar(50) NULL, del_to nvarchar(max) NULL, delivery_charges decimal(18,2) NULL, pay_term_id int NULL,
    supplier_no nvarchar(50) NULL, exp_del_date datetime NULL, order_notes nvarchar(4000) NULL, cancel_date datetime NULL, cancel_notes nvarchar(4000) NULL,
    po_no nvarchar(50) NULL, sitecode nvarchar(10) NULL, quote_ref nvarchar(50) NULL, ship_id bigint NULL, freight float NULL, currency_id bigint NULL,
    conv_rate float NULL, gst_percent float NULL, LumpDiscount float NULL, TaxRate float NULL, MiscValue float NULL);
CREATE TABLE purchase_req_details (pr_id nvarchar(20) NOT NULL PRIMARY KEY, po_req_no nvarchar(20) NULL, part_no nvarchar(255) NULL, part_desc nvarchar(4000) NULL,
    qty decimal(18,2) NULL, unit_price decimal(18,3) NULL, disc decimal(18,3) NULL, uom nvarchar(50) NULL, wo_no nvarchar(20) NULL,
    received_qty decimal(18,0) NULL, SubStoreCode nvarchar(10) NULL);
CREATE TABLE payment_term (pay_term_id int NOT NULL, pay_term_desc nvarchar(50) NULL);
CREATE TABLE ship_via (ship_id bigint NOT NULL, ship_name varchar(50) NULL);
CREATE TABLE currency_rate (currency_id bigint NOT NULL, currency_name nvarchar(1000) NULL);

-- ---------- Loop variables ----------
DECLARE @i int, @n int, @no nvarchar(20), @asset nvarchar(50), @site nvarchar(10), @loc nvarchar(50), @dept nvarchar(50), @emp nvarchar(50),
    @part nvarchar(255), @store nvarchar(10), @day datetime;

-- ---------- Organization ----------
INSERT INTO patchinfo VALUES (1, N'6.100.0.0'), (2, N'6.108.1.1');
INSERT INTO site VALUES (N'S1', N'Main plant'), (N'S2', N'North plant');
-- Three departments; D2 shares its code with a location below (4CSQL allows it, the cloud edition suffixes the location).
INSERT INTO department VALUES (N'D1', N'Production', N'S1', 1, N'30.05', N'31.23'), (N'D2', N'Utilities', N'S1', 1, NULL, NULL),
    (N'D3', N'Warehouse', N'S2', 1, NULL, NULL);
INSERT INTO location VALUES
    (N'L1', N'Line 1', N'Wear a helmet', N'D1', N'High', N'S1'), (N'L2', N'Line 2', NULL, N'D1', N'Medium', N'S1'),
    (N'L3', N'Boiler room', NULL, N'D2', N'Critical', N'S1'), (N'D2', N'Utilities yard', NULL, N'D2', NULL, N'S1'),
    (N'L4', N'Store hall', NULL, N'D3', N'Low', N'S2'), (N'L5', N'Loading bay', NULL, N'D3', NULL, N'S2');
INSERT INTO assetcategories VALUES (N'PUMP', N'Pumps'), (N'MOTOR', N'Motors');
INSERT INTO assetstatus VALUES (1, N'Active'), (2, N'Sent for repair'), (3, N'In-Active');
INSERT INTO warrantycontract VALUES (1, N'None'), (2, N'Warranty'), (3, N'Contract');
INSERT INTO relable VALUES (N'Asset', N'Equipment');
INSERT INTO ObjectCaptions VALUES (N'CurrAssetForm', N'Label6', N'Rated power');

-- ---------- 120 assets: A001-A060 at site S1 (locations L1, L2, L3, D2 in turn), A061-A120 at site S2 (L4, L5) ----------
SET @i = 1;
WHILE @i <= 120
BEGIN
    SET @asset = N'A' + RIGHT(N'00' + CAST(@i AS nvarchar(3)), 3);
    SET @site = CASE WHEN @i <= 60 THEN N'S1' ELSE N'S2' END;
    SET @loc = CASE WHEN @i <= 60 THEN CHOOSE((@i - 1) % 4 + 1, N'L1', N'L2', N'L3', N'D2') ELSE CHOOSE((@i - 1) % 2 + 1, N'L4', N'L5') END;
    SET @dept = CASE WHEN @loc IN (N'L1', N'L2') THEN N'D1' WHEN @loc IN (N'L3', N'D2') THEN N'D2' ELSE N'D3' END;
    INSERT INTO assets (AssetNumber, AssetDescription, LocationNo, AssetCatCode, Status, ModelNumber, SerialNumber, DateAcquired, PurchasePrice,
        SalvageValue, CurrentValue, Comments, Warranty_Contract, Warranty_ContractExpiry, DepartmentNo, Criticality, NotesToTech, EstLife, Manufacturer,
        SiteCode, OpNo, DowntimeCostPerHour, NameplateInfo1)
    VALUES (@asset,
        CASE WHEN @i = 3 THEN N'مضخة مياه رئيسية' ELSE CASE WHEN @i % 2 = 1 THEN N'Pump ' ELSE N'Motor ' END + @asset END,
        @loc, CASE WHEN @i % 2 = 1 THEN N'PUMP' ELSE N'MOTOR' END, CASE WHEN @i = 10 THEN 2 ELSE 1 END,
        N'M-' + CAST(@i AS nvarchar(5)), N'SN' + CAST(1000 + @i AS nvarchar(5)), DATEADD(day, @i, '2019-01-01'), 1000 + @i * 10,
        100, 800, NULL, CASE WHEN @i % 3 = 0 THEN 2 ELSE 1 END, CASE WHEN @i % 3 = 0 THEN DATEADD(year, 3, DATEADD(day, @i, '2019-01-01')) END,
        @dept, CHOOSE(@i % 3 + 1, N'Low', N'High', N'Critical'), NULL, 15, N'Acme', @site, N'OP' + CAST(@i AS nvarchar(5)), 25,
        CASE WHEN @i = 1 THEN N'15 kW' END);
    SET @i = @i + 1;
END;
INSERT INTO sibling VALUES (N'A001', N'A002');
INSERT INTO assetstransfer VALUES (1, N'A005', N'Installation', N'L2', N'S1', N'First installed on line 2', '2023-01-10'),
    (2, N'A005', N'Move', N'L1', N'S1', N'Moved to line 1', '2024-03-01');

-- ---------- Work: lookups and people ----------
INSERT INTO worktype VALUES (1, N'Corrective'), (2, N'Preventive'), (3, N'Breakdown');
INSERT INTO workpriority VALUES (1, N'Routine'), (2, N'Urgent'), (3, N'Emergency');
INSERT INTO workstatus VALUES (1, N'Open'), (2, N'In progress'), (3, N'Completed'), (4, N'Closed'), (5, N'Waiting for parts');
INSERT INTO workrequeststatus VALUES (1, N'Open'), (2, N'WO Raised'), (3, N'Cancelled');
INSERT INTO worktrade VALUES (1, N'Mechanical'), (2, N'Electrical');
INSERT INTO failurecause VALUES (N'F1', N'Wear', 1), (N'F2', N'Electrical fault', 1);
INSERT INTO employees VALUES
    (N'E1', N'Ahmed Ali', N'Technician', N'e1@example.com', N'0100000001', NULL, 50, 75, 1, N'S1', 1, 0),
    (N'E2', N'Mona Samir', N'Electrician', N'e2@example.com', NULL, N'0200000002', 55, 80, 2, N'S1', 1, 0),
    (N'E3', N'Karim Adel', N'Technician', NULL, NULL, NULL, 45, NULL, 1, N'S2', 1, 0),
    (N'E4', N'Sara Hany', N'Planner', N'e4@example.com', NULL, NULL, NULL, NULL, NULL, NULL, 1, 1),
    (N'E5', N'Delta Services', N'Contractor', NULL, NULL, NULL, 90, NULL, 2, N'S2', 0, 0);

-- ---------- 300 work orders: W0001-W0100 closed with their details, W0101-W0200 completed, W0201-W0300 PM and open work ----------
SET @i = 1;
WHILE @i <= 300
BEGIN
    SET @no = N'W' + RIGHT(N'000' + CAST(@i AS nvarchar(4)), 4);
    SET @n = (@i - 1) % 120 + 1;
    SET @asset = N'A' + RIGHT(N'00' + CAST(@n AS nvarchar(3)), 3);
    SET @site = CASE WHEN @n <= 60 THEN N'S1' ELSE N'S2' END;
    SET @loc = CASE WHEN @n <= 60 THEN CHOOSE((@n - 1) % 4 + 1, N'L1', N'L2', N'L3', N'D2') ELSE CHOOSE((@n - 1) % 2 + 1, N'L4', N'L5') END;
    SET @emp = N'E' + CAST((@i - 1) % 5 + 1 AS nvarchar(2));
    SET @day = DATEADD(day, @i, '2024-01-01');
    -- W0001 is raised at L1 for asset A002, which sits at L2: the work order keeps both.
    IF @i = 1 SELECT @asset = N'A002', @loc = N'L1', @site = N'S1';
    -- W0221-W0223 are round (multi-asset PM) work orders: no single asset, a site each.
    IF @i BETWEEN 221 AND 223 SELECT @asset = NULL, @loc = NULL, @site = CASE WHEN @i = 222 THEN N'S2' ELSE N'S1' END;
    INSERT INTO workorders (WorkorderNo, RequestorNo, EmployeeNo, AssetNo, LocationNo, ProblemDescription, DateReceived, EstDateStart, ActDateStart,
        ActDateEnd, DateRequired, EstDuration, ActionTaken, FailureCauseCode, WorkType, CauseDescription, PreventionTaken, WorkStatus, WorkPriority, WOTrade,
        SiteCode, DownTime, Notes, requestby, PMNo, TaskNo, PMTarStartDate)
    VALUES (@no, @emp, @emp, @asset, @loc,
        CASE WHEN @i BETWEEN 201 AND 223 THEN N'Planned maintenance' ELSE N'Leak at ' + ISNULL(@asset, N'the round') + CHAR(10) + N'Seen by the operator' END,
        @day, @day, CASE WHEN @i <= 223 THEN @day END, CASE WHEN @i <= 223 THEN DATEADD(hour, 3, @day) END, DATEADD(day, 7, @day), 2,
        CASE WHEN @i <= 200 THEN N'Replaced the seal' END, CASE WHEN @i <= 100 THEN N'F1' END,
        CASE WHEN @i BETWEEN 201 AND 223 THEN 2 WHEN @i % 10 = 0 THEN 3 ELSE 1 END,
        CASE WHEN @i <= 100 THEN N'Worn seal' END, CASE WHEN @i <= 100 THEN N'Check seals monthly' END,
        CASE WHEN @i <= 100 THEN 4 WHEN @i <= 200 THEN 3 WHEN @i <= 222 THEN 4 ELSE CHOOSE(@i % 3 + 1, 1, 2, 5) END,
        (@i - 1) % 3 + 1, (@i - 1) % 2 + 1, @site, CASE WHEN @i % 4 = 0 THEN 1.5 END,
        CASE WHEN @i <= 100 THEN N'Checked by the shift lead' END, NULL,
        CASE WHEN @i BETWEEN 201 AND 220 THEN N'PM0' + CAST((@i - 201) % 7 + 1 AS nvarchar(2)) WHEN @i BETWEEN 221 AND 223 THEN N'PM10' END,
        CASE WHEN @i BETWEEN 201 AND 220 THEN N'C1' WHEN @i BETWEEN 221 AND 223 THEN N'C3' END,
        CASE WHEN @i BETWEEN 201 AND 223 THEN @day END);
    IF @i <= 100
    BEGIN
        INSERT INTO assigntoworkorder VALUES (@emp, @no);
        INSERT INTO workorderlabor VALUES (@i, @no, @emp, N'Replaced the seal', 2, 0.5, 0, 0, 0, @day, DATEADD(hour, 4, @day), 2.5, 125);
        INSERT INTO direct VALUES (@i, N'Seal kit', @day, N'PR-' + CAST(@i AS nvarchar(5)), @no, 1, 40, N'Local supplier', N'INV-' + CAST(@i AS nvarchar(5)));
        INSERT INTO jobtask VALUES (@i * 2 - 1, 1, N'Isolate the pump', NULL, @no), (@i * 2, 2, N'Replace the seal', N'Done', @no);
        INSERT INTO WOStatusAudit VALUES (N'S' + CAST(@i * 2 - 1 AS nvarchar(8)), @no, 1, @day, @emp),
            (N'S' + CAST(@i * 2 AS nvarchar(8)), @no, 4, DATEADD(hour, 4, @day), @emp);
    END;
    SET @i = @i + 1;
END;

-- ---------- 150 work requests: R0001-R0100 raised into W0101-W0200 ----------
SET @i = 1;
WHILE @i <= 150
BEGIN
    SET @n = (@i - 1) % 120 + 1;
    SET @asset = N'A' + RIGHT(N'00' + CAST(@n AS nvarchar(3)), 3);
    SET @site = CASE WHEN @n <= 60 THEN N'S1' ELSE N'S2' END;
    SET @loc = CASE WHEN @n <= 60 THEN CHOOSE((@n - 1) % 4 + 1, N'L1', N'L2', N'L3', N'D2') ELSE CHOOSE((@n - 1) % 2 + 1, N'L4', N'L5') END;
    SET @day = DATEADD(day, @i, '2024-01-01');
    INSERT INTO worequest VALUES (N'R' + RIGHT(N'000' + CAST(@i AS nvarchar(4)), 4), @site,
        CASE WHEN @i <= 100 THEN 2 WHEN @i <= 140 THEN 1 ELSE 3 END, @day, N'Noise from ' + @asset, DATEADD(day, 3, @day), 1, 2,
        N'E' + CAST((@i - 1) % 5 + 1 AS nvarchar(2)), @asset,
        CASE WHEN @i <= 100 THEN N'W' + RIGHT(N'000' + CAST(@i + 100 AS nvarchar(4)), 4) END, NULL, @loc, N'Operator ' + CAST(@i AS nvarchar(5)), N'1234');
    SET @i = @i + 1;
END;

-- ---------- PM: 3 tasks, 10 schedules (PM10 is a round across both sites), 2 meters ----------
INSERT INTO pmchecklist VALUES (N'C1', N'Monthly pump check', 1.5, N'Check the seals and the bearings', 1), (N'C2', N'Motor inspection', 1, NULL, 1),
    (N'C3', N'Utilities round', 2, NULL, 1);
INSERT INTO checklistelements VALUES (1, N'C1', 1, N'Check the seals'), (2, N'C1', 2, N'Check the bearings'), (3, N'C1', 3, N'Record the pressure'),
    (4, N'C2', 1, N'Measure the current'), (5, N'C2', 2, N'Clean the fan'), (6, N'C3', 1, N'Read the gauge'), (7, N'C3', 2, N'Look for leaks');
INSERT INTO checklistInv VALUES (N'C1', N'P001', 2), (N'C2', N'P002', 1.5);
SET @i = 1;
WHILE @i <= 7
BEGIN
    SET @asset = N'A' + RIGHT(N'00' + CAST(10 + @i AS nvarchar(3)), 3);
    INSERT INTO pmschedule VALUES (N'PM0' + CAST(@i AS nvarchar(2)), N'Pump check ' + @asset, @asset, NULL, CASE WHEN @i = 6 THEN N'C2' ELSE N'C1' END,
        2, CASE WHEN @i = 7 THEN 7 ELSE 28 END, 1, '2024-01-01', '2026-10-01', '2026-12-01',
        CASE @i WHEN 2 THEN N'2' WHEN 3 THEN N'3' WHEN 4 THEN N'4' WHEN 5 THEN N'5' ELSE N'1' END, N'1', 10, 1, N'1', 1, 2, 'S1', 1, NULL, 0);
    SET @i = @i + 1;
END;
INSERT INTO pmschedule VALUES
    (N'PM08', N'Store hall inspection', NULL, N'L4', N'C2', 1, 28, 3, '2024-01-01', '2026-10-01', '2027-01-01', N'1', N'2', 4, 1, N'2', NULL, NULL, 'S2', 2, NULL, 0),
    (N'PM09', N'Production section check', NULL, NULL, N'C1', 1, 28, 1, '2024-01-01', '2026-11-01', '2026-12-01', N'1', N'3', 6, 1, N'1', NULL, NULL, 'S1', 1, N'D1', 0),
    (N'PM10', N'Utilities round', NULL, NULL, N'C3', 1, 7, 1, '2024-01-01', '2026-11-20', '2026-11-27', N'1', N'1', 40, 1, N'1', NULL, NULL, 'S1', 1, NULL, 1);
INSERT INTO PMScheduleAssets VALUES (N'PM10', 1, N'A001'), (N'PM10', 2, N'A002'), (N'PM10', 3, N'A061'), (N'PM10', 4, N'A062');
INSERT INTO multiplepm VALUES (N'PM01', N'C1', 1), (N'PM01', N'C2', 2);
INSERT INTO pmmeters VALUES
    (N'M1', N'Running hours', N'A021', N'Incremental', NULL, NULL, 1200, NULL, NULL, N'C2', N'hours', 500, 1500, 28, 3, '2027-01-01', 2, 1, N'1', 1, 1, 'S1', 24),
    (N'M2', N'Discharge pressure', N'A070', N'Threshold', 2, 8, 5, N'C1', N'C1', NULL, N'bar', NULL, NULL, NULL, NULL, NULL, 0, 1, N'2', 0, 1, 'S2', NULL);
SET @i = 1;
WHILE @i <= 10
BEGIN
    INSERT INTO readings VALUES (@i, DATEADD(day, @i, '2026-10-01'), CASE WHEN @i % 2 = 1 THEN N'M1' ELSE N'M2' END,
        CASE WHEN @i % 2 = 1 THEN 1000 + @i * 20 ELSE 4 + @i / 10.0 END);
    SET @i = @i + 1;
END;
-- PM steps recorded on the round work orders, per asset, and on one open work order.
INSERT INTO workorderelements VALUES
    (1, 1, N'Read the gauge', N'W0221', NULL, N'A001', N'4.2', NULL, 1), (2, 2, N'Look for leaks', N'W0221', N'None', N'A001', NULL, N'Dry', 1),
    (3, 1, N'Read the gauge', N'W0221', NULL, N'A002', N'4.4', NULL, 2), (4, 2, N'Look for leaks', N'W0221', NULL, N'A002', NULL, N'Small drip', 2),
    (5, 1, N'Read the gauge', N'W0222', NULL, N'A061', N'3.9', NULL, 3), (6, 2, N'Look for leaks', N'W0222', NULL, N'A061', NULL, N'Dry', 3),
    (7, 1, N'Read the gauge', N'W0222', NULL, N'A062', N'4.0', NULL, 4), (8, 2, N'Look for leaks', N'W0222', NULL, N'A062', NULL, N'Dry', 4),
    (9, 1, N'Check the seals', N'W0224', NULL, N'A104', NULL, NULL, 0), (10, 2, N'Check the bearings', N'W0224', NULL, N'A104', NULL, NULL, 0);

-- ---------- Materials: 2 suppliers, 3 stores, 80 parts, 200 stock transactions (one transfer), 1 purchase order ----------
INSERT INTO suppliers VALUES
    (N'SUP1', N'Delta Bearings', N'Hany Fawzy', N'12 Industrial Zone', N'Cairo', N'11511', N'Cairo', N'Egypt', N'0223456789', NULL, N'Bearings and seals',
        N'ACC-1', 1, N'sales@example.com'),
    (N'SUP2', N'Nile Motors', NULL, NULL, N'Alexandria', NULL, NULL, N'Egypt', NULL, N'0334567890', NULL, NULL, 1, NULL);
INSERT INTO substore VALUES (N'MS1', N'Main store', N'S1', 1), (N'MS2', N'Spares cage', N'S1', 0), (N'NS1', N'North store', N'S2', 0);
SET @i = 1;
WHILE @i <= 80
BEGIN
    SET @part = N'P' + RIGHT(N'00' + CAST(@i AS nvarchar(3)), 3);
    INSERT INTO stockcode VALUES (@part, CASE WHEN @i % 2 = 1 THEN N'Bearing 62' ELSE N'Seal kit ' END + CAST(@i AS nvarchar(3)), N'EA',
        CASE WHEN @i % 2 = 1 THEN N'Bearings' ELSE N'Seals' END, N'A', N'R' + CAST(@i AS nvarchar(3)), 12.5, NULL, CASE WHEN @i <= 60 THEN N'S1' ELSE N'S2' END,
        14, 12, 0, 2, 10, NULL, N'SKF', NULL, NULL, 0, 1, 0, CASE WHEN @i = 3 THEN N'SUP1' END);
    IF @i <= 40 INSERT INTO stockcode_levels VALUES (@part, N'MS1', 20, 4, 2, NULL, 10);
    SET @i = @i + 1;
END;
INSERT INTO stock_alternative VALUES (N'P001', N'P002');
INSERT INTO stock_code_supplier VALUES (N'P001', N'SUP1'), (N'P002', N'SUP2');
INSERT INTO payment_term VALUES (1, N'30 days');
INSERT INTO ship_via VALUES (1, 'Road');
INSERT INTO currency_rate VALUES (1, N'EGP');
INSERT INTO purchase_req_master VALUES (N'PR1', '2024-02-01', '2024-02-03', 3, 2, N'Sara Hany', N'Ahmed Ali', N'Main store', 50, 1, N'SUP1', '2024-02-15',
    N'Urgent seals', NULL, NULL, N'PO1', N'S1', N'Q-77', 1, 20, 1, 1, 14, 0, 0, 0);
INSERT INTO purchase_req_details VALUES (N'PRD1', N'PR1', N'P001', N'Bearing 621', 10, 12.5, 0, N'EA', NULL, 10, N'MS1'),
    (N'PRD2', N'PR1', N'P002', N'Seal kit 2', 10, 8, 5, N'EA', N'W0001', 10, N'MS1');
-- 99 receipts (every part once, P001-P019 twice) and the transfer's receiving half.
SET @i = 1;
WHILE @i <= 99
BEGIN
    SET @n = (@i - 1) % 80 + 1;
    SET @part = N'P' + RIGHT(N'00' + CAST(@n AS nvarchar(3)), 3);
    SET @store = CASE WHEN @n <= 60 THEN N'MS1' ELSE N'NS1' END;
    INSERT INTO receive VALUES (@i, @part, DATEADD(day, @i, '2024-02-01'), N'MRN-' + CAST(@i AS nvarchar(5)), N'Delta Bearings', 10,
        CASE WHEN @i <= 2 THEN N'PO1' END, 5.5, CASE WHEN @n <= 60 THEN N'S1' ELSE N'S2' END, @store, NULL, NULL, NULL, NULL, NULL, DATEADD(day, @i, '2024-02-01'));
    SET @i = @i + 1;
END;
INSERT INTO receive VALUES (100, N'P001', '2024-06-01', N'IWT-1', NULL, 2, NULL, 5.5, N'S1', N'MS2', NULL, NULL, N'Moved to the cage', N'MS1', 1, '2024-06-01');
-- 79 issues to work orders and the transfer's sending half.
SET @i = 1;
WHILE @i <= 79
BEGIN
    SET @part = N'P' + RIGHT(N'00' + CAST(@i AS nvarchar(3)), 3);
    INSERT INTO issue VALUES (@i, @part, DATEADD(day, @i, '2024-03-01'), N'ISS-' + CAST(@i AS nvarchar(5)), 3,
        CASE WHEN @i <= 50 THEN N'W' + RIGHT(N'000' + CAST(@i AS nvarchar(4)), 4) END, 5.5, CASE WHEN @i <= 60 THEN N'S1' ELSE N'S2' END,
        CASE WHEN @i <= 60 THEN N'MS1' ELSE N'NS1' END, NULL, NULL, NULL, NULL, N'E1');
    SET @i = @i + 1;
END;
INSERT INTO issue VALUES (80, N'P001', '2024-06-01', N'IWT-1', 2, NULL, 5.5, N'S1', N'MS1', NULL, N'MS2', 1, N'Moved to the cage', N'E1');
SET @i = 1;
WHILE @i <= 10
BEGIN
    SET @part = N'P' + RIGHT(N'00' + CAST(@i AS nvarchar(3)), 3);
    INSERT INTO [return] VALUES (@i, @part, N'RET-' + CAST(@i AS nvarchar(5)), 1, DATEADD(day, @i, '2024-04-01'), N'Ahmed Ali', N'Not used',
        N'W' + RIGHT(N'000' + CAST(@i AS nvarchar(4)), 4), N'S1', 5.5, N'MS1', NULL);
    SET @part = N'P' + RIGHT(N'00' + CAST(10 + @i AS nvarchar(3)), 3);
    INSERT INTO adjustment VALUES (@i, @part, DATEADD(day, @i, '2024-05-01'), N'Sara Hany', -1, N'Count', 5.5, N'S1', N'MS1', NULL);
    SET @i = @i + 1;
END;
-- 4CSQL's stored balances agree with the ledger, so the import reports no balance differences.
UPDATE s SET StockBalance =
    ISNULL((SELECT SUM(QtyRec) FROM receive r WHERE r.Stockcode = s.StockNo), 0)
    - ISNULL((SELECT SUM(QtyIssue) FROM issue i WHERE i.StockNo = s.StockNo), 0)
    + ISNULL((SELECT SUM(Qty) FROM [return] t WHERE t.StockNo = s.StockNo), 0)
    + ISNULL((SELECT SUM(QtyAdj) FROM adjustment a WHERE a.StockNo = s.StockNo), 0)
FROM stockcode s;
