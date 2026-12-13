\set ON_ERROR_STOP on
\getenv migrator_role SMARTLOST_MIGRATOR_ROLE
\getenv runtime_role SMARTLOST_RUNTIME_ROLE
\getenv migrator_verifier SMARTLOST_MIGRATOR_VERIFIER
\getenv runtime_verifier SMARTLOST_RUNTIME_VERIFIER
\getenv expected_database PGDATABASE

BEGIN;

-- Fail before granting anything if the job is connected to the wrong service.
SELECT 1 / CASE
    WHEN current_user = 'smartlost_admin'
      AND current_database() = :'expected_database'
      AND current_database() IN ('smartlost_auth', 'smartlost_listings', 'smartlost_matching')
      AND :'migrator_role' = current_database() || '_migrator'
      AND :'runtime_role' = current_database() || '_runtime'
    THEN 1 ELSE 0
END;

SELECT format('CREATE ROLE %I LOGIN', name)
FROM (VALUES (:'migrator_role'), (:'runtime_role')) AS roles(name)
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = roles.name)
\gexec

ALTER ROLE :"migrator_role" LOGIN NOCREATEDB NOCREATEROLE PASSWORD :'migrator_verifier';
ALTER ROLE :"runtime_role" LOGIN NOCREATEDB NOCREATEROLE PASSWORD :'runtime_verifier';

REVOKE ALL ON DATABASE :"expected_database" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"expected_database" TO :"migrator_role", :"runtime_role";
-- Listings uses a temporary table during its category deduplication migration.
SELECT current_database() = 'smartlost_listings' AS is_listings \gset
\if :is_listings
GRANT TEMPORARY ON DATABASE :"expected_database" TO :"migrator_role";
\endif
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO :"migrator_role";
GRANT USAGE ON SCHEMA public TO :"runtime_role";

-- Azure requires the administrator to create the untrusted vector extension.
SELECT current_database() = 'smartlost_matching' AS is_matching \gset
\if :is_matching
CREATE EXTENSION IF NOT EXISTS vector;
\endif

GRANT :"migrator_role" TO CURRENT_USER WITH SET TRUE;
SET ROLE :"migrator_role";
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO :"runtime_role";
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO :"runtime_role";
SELECT format('REVOKE INSERT, UPDATE, DELETE ON TABLE public."__EFMigrationsHistory" FROM %I', :'runtime_role')
WHERE to_regclass('public."__EFMigrationsHistory"') IS NOT NULL
\gexec
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO :"runtime_role";
ALTER DEFAULT PRIVILEGES IN SCHEMA public
    GRANT USAGE, SELECT ON SEQUENCES TO :"runtime_role";
RESET ROLE;
REVOKE :"migrator_role" FROM CURRENT_USER;

COMMIT;
