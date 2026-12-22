CREATE EXTENSION IF NOT EXISTS dblink;

DO $$
DECLARE
    db TEXT;
BEGIN
    FOREACH db IN ARRAY ARRAY['dg-notification-db', 'dg-hangfire-db', 'dg-notification-identity-db'] LOOP
        IF NOT EXISTS (SELECT FROM pg_database WHERE datname = db) THEN
            PERFORM dblink_exec('dbname=' || quote_literal(current_database()), format('CREATE DATABASE %I', db));
        END IF;
    END LOOP;
END $$;
