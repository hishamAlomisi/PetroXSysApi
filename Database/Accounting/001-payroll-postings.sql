IF OBJECT_ID(N'petrox_api.PayrollPostings',N'U') IS NULL
BEGIN
    CREATE TABLE petrox_api.PayrollPostings
    (
        AccountId bigint NOT NULL,
        PayrollYear int NOT NULL,
        PayrollMonth int NOT NULL,
        EmployeeId bigint NOT NULL,
        EntryId bigint NOT NULL,
        UserId bigint NOT NULL,
        CreatedUtc datetime2(3) NOT NULL CONSTRAINT DF_PayrollPostings_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_PayrollPostings PRIMARY KEY(AccountId,PayrollYear,PayrollMonth),
        CONSTRAINT FK_PayrollPostings_Entry FOREIGN KEY(EntryId) REFERENCES dbo.tblEntries(ID) ON DELETE CASCADE,
        CONSTRAINT CK_PayrollPostings_Month CHECK(PayrollMonth BETWEEN 1 AND 12),
        CONSTRAINT CK_PayrollPostings_Year CHECK(PayrollYear BETWEEN 1900 AND 2100)
    );
    CREATE UNIQUE INDEX UX_PayrollPostings_Entry ON petrox_api.PayrollPostings(EntryId);
END;
