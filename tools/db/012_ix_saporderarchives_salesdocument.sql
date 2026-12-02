-- Index SapOrderArchives (02/12/2026) : la table (~34 000 lignes) n'a qu'un index sur Id.
-- Le rapport legend (GetLegendBusinessQueryHandler, ~2 300 appels / semaine) cherche désormais
-- l'archive commande par commande via SalesDocument : sans cet index, chaque commande relirait
-- toute la table. À EXÉCUTER AVANT de déployer l'API kiosque qui contient ce changement.
-- Idempotent, en ligne (ONLINE = ON : la table reste utilisable pendant la création).
-- Retour arrière : 012_ix_saporderarchives_salesdocument_rollback.sql

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'dbo.SapOrderArchives') AND name = N'IX_SapOrderArchives_SalesDocument')
    CREATE NONCLUSTERED INDEX IX_SapOrderArchives_SalesDocument
        ON dbo.SapOrderArchives (SalesDocument)
        INCLUDE (IsSuccess, OperationType)
        WITH (ONLINE = ON);

-- Contrôle : 1 ligne attendue.
SELECT i.name AS IndexName, i.type_desc AS TypeIndex
FROM sys.indexes i
WHERE i.object_id = OBJECT_ID(N'dbo.SapOrderArchives')
  AND i.name = N'IX_SapOrderArchives_SalesDocument';
