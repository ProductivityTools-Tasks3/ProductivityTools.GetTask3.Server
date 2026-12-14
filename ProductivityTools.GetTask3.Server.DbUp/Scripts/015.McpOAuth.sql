-- MCP OAuth 2.1 tables (clients, authorization codes, refresh tokens, signing keys)

IF OBJECT_ID('[gt].[OAuthSigningKey]', 'U') IS NULL
BEGIN
    CREATE TABLE [gt].[OAuthSigningKey]
    (
        [KeyId] NVARCHAR(64) NOT NULL,
        [SecretBase64] NVARCHAR(256) NOT NULL,
        [IsActive] BIT NOT NULL CONSTRAINT [DF_OAuthSigningKey_IsActive] DEFAULT (1),
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_OAuthSigningKey_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_OAuthSigningKey] PRIMARY KEY CLUSTERED ([KeyId])
    );
END;
GO

IF OBJECT_ID('[gt].[OAuthClient]', 'U') IS NULL
BEGIN
    CREATE TABLE [gt].[OAuthClient]
    (
        [ClientId] NVARCHAR(256) NOT NULL,
        [ClientName] NVARCHAR(256) NOT NULL,
        [RedirectUrisJson] NVARCHAR(MAX) NOT NULL,
        [GrantTypes] NVARCHAR(256) NOT NULL,
        [ResponseTypes] NVARCHAR(256) NOT NULL,
        [TokenEndpointAuthMethod] NVARCHAR(64) NOT NULL,
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_OAuthClient_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_OAuthClient] PRIMARY KEY CLUSTERED ([ClientId])
    );
END;
GO

IF OBJECT_ID('[gt].[OAuthAuthorizationCode]', 'U') IS NULL
BEGIN
    CREATE TABLE [gt].[OAuthAuthorizationCode]
    (
        [CodeHash] NVARCHAR(128) NOT NULL,
        [ClientId] NVARCHAR(256) NOT NULL,
        [UserEmail] NVARCHAR(256) NOT NULL,
        [RedirectUri] NVARCHAR(1024) NOT NULL,
        [Scope] NVARCHAR(512) NOT NULL,
        [Resource] NVARCHAR(512) NULL,
        [CodeChallenge] NVARCHAR(256) NOT NULL,
        [CodeChallengeMethod] NVARCHAR(32) NOT NULL,
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_OAuthAuthorizationCode_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        [ExpiresAt] DATETIME2 NOT NULL,
        [UsedAt] DATETIME2 NULL,
        CONSTRAINT [PK_OAuthAuthorizationCode] PRIMARY KEY CLUSTERED ([CodeHash])
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_OAuthAuthorizationCode_ExpiresAt' AND object_id = OBJECT_ID('[gt].[OAuthAuthorizationCode]'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_OAuthAuthorizationCode_ExpiresAt
    ON [gt].[OAuthAuthorizationCode] ([ExpiresAt]);
END;
GO

IF OBJECT_ID('[gt].[OAuthRefreshToken]', 'U') IS NULL
BEGIN
    CREATE TABLE [gt].[OAuthRefreshToken]
    (
        [TokenHash] NVARCHAR(128) NOT NULL,
        [ClientId] NVARCHAR(256) NOT NULL,
        [UserEmail] NVARCHAR(256) NOT NULL,
        [Scope] NVARCHAR(512) NOT NULL,
        [Resource] NVARCHAR(512) NULL,
        [CreatedAt] DATETIME2 NOT NULL CONSTRAINT [DF_OAuthRefreshToken_CreatedAt] DEFAULT (SYSUTCDATETIME()),
        [ExpiresAt] DATETIME2 NOT NULL,
        [RevokedAt] DATETIME2 NULL,
        CONSTRAINT [PK_OAuthRefreshToken] PRIMARY KEY CLUSTERED ([TokenHash])
    );
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_OAuthRefreshToken_UserEmail' AND object_id = OBJECT_ID('[gt].[OAuthRefreshToken]'))
BEGIN
    CREATE NONCLUSTERED INDEX IX_OAuthRefreshToken_UserEmail
    ON [gt].[OAuthRefreshToken] ([UserEmail])
    INCLUDE ([ClientId], [ExpiresAt], [RevokedAt]);
END;
GO
