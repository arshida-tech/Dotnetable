CREATE TABLE [dbo].[PostBalePublications] (
    [PostID] INT NOT NULL,
    [MessageId] NVARCHAR (40) NULL,
    [PublishedAt] DATETIME NOT NULL,
    CONSTRAINT [PK_PostBalePublications] PRIMARY KEY CLUSTERED ([PostID] ASC),
    CONSTRAINT [FK_PostBalePublications_Posts] FOREIGN KEY ([PostID]) REFERENCES [dbo].[Posts] ([PostID])
);
