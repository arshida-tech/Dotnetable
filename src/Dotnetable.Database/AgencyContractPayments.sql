CREATE TABLE [dbo].[AgencyContractPayments] (
    [AgencyContractPaymentID] INT IDENTITY (1, 1) NOT NULL PRIMARY KEY,
    [AgencyContractInstallmentID] INT NOT NULL,
    [PaymentGatewayID] INT NULL,
    [BankAccountID] INT NULL,
    [CreatedByMemberID] INT NOT NULL,
    [ReviewedByMemberID] INT NULL,
    [CreatedAt] DATETIME NOT NULL,
    [ReviewedAt] DATETIME NULL,
    [Amount] DECIMAL(18, 2) NOT NULL,
    [CurrencyCode] NVARCHAR(3) NOT NULL,
    [Status] TINYINT NOT NULL,
    [ReturnKey] UNIQUEIDENTIFIER NOT NULL,
    [Authority] NVARCHAR(256) NULL,
    [Reference] NVARCHAR(150) NULL,
    [ReceiptJpeg] VARBINARY(MAX) NULL,
    CONSTRAINT [FK_AgencyContractPayments_AgencyContractInstallments_AgencyContractInstallmentID] FOREIGN KEY ([AgencyContractInstallmentID]) REFERENCES [dbo].[AgencyContractInstallments] ([AgencyContractInstallmentID]),
    CONSTRAINT [FK_AgencyContractPayments_PaymentGateways_PaymentGatewayID] FOREIGN KEY ([PaymentGatewayID]) REFERENCES [dbo].[PaymentGateways] ([PaymentGatewayID]),
    CONSTRAINT [FK_AgencyContractPayments_BankAccounts_BankAccountID] FOREIGN KEY ([BankAccountID]) REFERENCES [dbo].[BankAccounts] ([BankAccountID])
);
GO
CREATE UNIQUE INDEX [IX_AgencyContractPayments_ReturnKey] ON [dbo].[AgencyContractPayments] ([ReturnKey]);
GO
CREATE INDEX [IX_AgencyContractPayments_AgencyContractInstallmentID] ON [dbo].[AgencyContractPayments] ([AgencyContractInstallmentID]);
GO
CREATE INDEX [IX_AgencyContractPayments_PaymentGatewayID] ON [dbo].[AgencyContractPayments] ([PaymentGatewayID]);
GO
CREATE INDEX [IX_AgencyContractPayments_BankAccountID] ON [dbo].[AgencyContractPayments] ([BankAccountID]);
GO
