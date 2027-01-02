\set ON_ERROR_STOP on
\getenv scaler_verifier SMARTLOST_MATCHING_SCALER_VERIFIER

BEGIN;

SELECT 1 / CASE
    WHEN current_user = 'smartlost_admin'
      AND current_database() = 'smartlost_matching'
      AND :'scaler_verifier' LIKE 'SCRAM-SHA-256$%'
    THEN 1 ELSE 0
END;

SELECT 'CREATE ROLE smartlost_matching_scaler LOGIN'
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'smartlost_matching_scaler')
\gexec

ALTER ROLE smartlost_matching_scaler LOGIN NOCREATEDB NOCREATEROLE PASSWORD :'scaler_verifier';
GRANT CONNECT ON DATABASE smartlost_matching TO smartlost_matching_scaler;
GRANT USAGE ON SCHEMA public TO smartlost_matching_scaler;

SELECT pg_has_role(current_user, 'smartlost_matching_migrator', 'SET') AS can_set_migrator
\gset
\if :can_set_migrator
\else
GRANT smartlost_matching_migrator TO CURRENT_USER WITH SET TRUE;
\endif

SET ROLE smartlost_matching_migrator;
GRANT SELECT ("State", "AvailableAt") ON TABLE public."PhotoAnalyses" TO smartlost_matching_scaler;
GRANT SELECT ("State", "DueAt") ON TABLE public."PhotoFocusJobs" TO smartlost_matching_scaler;
GRANT SELECT ("IsPublicationWork", "State", "LeaseExpiresAtUtc", "NextAttemptAtUtc")
    ON TABLE public."EmbeddingPreparationTasks" TO smartlost_matching_scaler;
GRANT SELECT ("AvailableAt") ON TABLE public."AutomaticSuggestionWork" TO smartlost_matching_scaler;
GRANT SELECT ("LexicallyIndexed", "Eligible", "ChangeSequence", "CurrentPhotoId")
    ON TABLE public."SearchListings" TO smartlost_matching_scaler;
RESET ROLE;

\if :can_set_migrator
\else
REVOKE smartlost_matching_migrator FROM CURRENT_USER;
\endif

COMMIT;
