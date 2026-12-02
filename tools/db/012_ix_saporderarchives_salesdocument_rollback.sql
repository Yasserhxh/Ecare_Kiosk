-- Retour arrière de 012_ix_saporderarchives_salesdocument.sql : supprime uniquement cet index.
-- Aucune donnée n'est touchée. Ne pas l'exécuter tant que l'API kiosque avec le rapport
-- « OUTER APPLY par commande » est déployée : le rapport redeviendrait lent.

DROP INDEX IF EXISTS IX_SapOrderArchives_SalesDocument ON dbo.SapOrderArchives;
