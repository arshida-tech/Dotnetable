CREATE TABLE [dbo].[ProductBalePublications] (
    [ProductID] INT NOT NULL,
    [MessageId] NVARCHAR (40) NULL,
    [PublishedAt] DATETIME NOT NULL,
    CONSTRAINT [PK_ProductBalePublications] PRIMARY KEY CLUSTERED ([ProductID] ASC),
    CONSTRAINT [FK_ProductBalePublications_Products] FOREIGN KEY ([ProductID]) REFERENCES [dbo].[Products] ([ProductID])
);
