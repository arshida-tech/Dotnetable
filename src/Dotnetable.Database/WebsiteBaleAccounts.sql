CREATE TABLE [dbo].[WebsiteBaleAccounts] (
    [WebsiteBaleAccountID] INT IDENTITY (1, 1) NOT NULL,
    [WebsiteID] INT NOT NULL,
    [Title] NVARCHAR (80) NOT NULL CONSTRAINT [DF_WebsiteBaleAccounts_Title] DEFAULT (N''),
    [LanguageCode] NVARCHAR (10) NULL,
    [BotToken] NVARCHAR (MAX) NOT NULL,
    [ChatId] NVARCHAR (80) NOT NULL,
    [Username] NVARCHAR (100) NULL,
    [IsActive] BIT NOT NULL,
    [UpdatedAt] DATETIME NOT NULL,
    CONSTRAINT [PK_WebsiteBaleAccounts] PRIMARY KEY CLUSTERED ([WebsiteBaleAccountID] ASC),
    CONSTRAINT [FK_WebsiteBaleAccounts_Websites] FOREIGN KEY ([WebsiteID]) REFERENCES [dbo].[Websites] ([WebsiteID])
);

GO

CREATE NONCLUSTERED INDEX [IX_WebsiteBaleAccounts_WebsiteID]
    ON [dbo].[WebsiteBaleAccounts] ([WebsiteID] ASC);

GO

EXECUTE sp_addextendedproperty @name = N'MS_Description', @value = N'Bale bots a website publishes through. A website may have several. BotToken is encrypted.', @level0type = N'SCHEMA', @level0name = N'dbo', @level1type = N'TABLE', @level1name = N'WebsiteBaleAccounts';
