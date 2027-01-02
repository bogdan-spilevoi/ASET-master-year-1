\set ON_ERROR_STOP on
\getenv scaler_verifier SMARTLOST_OUTBOX_SCALER_VERIFIER

BEGIN;

SELECT 1 / CASE
    WHEN current_user = 'smartlost_admin'
      AND current_database() IN ('smartlost_auth', 'smartlost_listings')
      AND :'scaler_verifier' LIKE 'SCRAM-SHA-256$%'
    THEN 1 ELSE 0
END;

SELECT current_database() AS database_name,
       current_database() || '_migrator' AS migrator_role,
       current_database() || '_outbox_scaler' AS scaler_role,
       current_database() = 'smartlost_listings' AS is_listings
\gset

SELECT format('CREATE ROLE %I LOGIN', :'scaler_role')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'scaler_role')
\gexec

ALTER ROLE :"scaler_role" LOGIN NOCREATEDB NOCREATEROLE PASSWORD :'scaler_verifier';
GRANT CONNECT ON DATABASE :"database_name" TO :"scaler_role";
GRANT USAGE ON SCHEMA public TO :"scaler_role";

SELECT pg_has_role(current_user, :'migrator_role', 'SET') AS can_set_migrator
\gset
\if :can_set_migrator
\else
GRANT :"migrator_role" TO CURRENT_USER WITH SET TRUE;
\endif

SET ROLE :"migrator_role";
GRANT SELECT ("ProcessedOn", "DeadLetteredAt", "NextAttemptAt", "LeaseExpiresAt", "Type")
    ON TABLE public."OutboxMessages" TO :"scaler_role";
\if :is_listings
GRANT SELECT ("CategoryId") ON TABLE public."CatalogSearchRefresh" TO :"scaler_role";
\endif
RESET ROLE;

\if :can_set_migrator
\else
REVOKE :"migrator_role" FROM CURRENT_USER;
\endif

COMMIT;
