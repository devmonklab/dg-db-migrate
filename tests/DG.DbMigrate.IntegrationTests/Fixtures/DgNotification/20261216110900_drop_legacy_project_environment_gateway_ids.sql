-- Cutover requires the old API and workers to be stopped before running this migration.
-- Reconcile amendments since the additive backfill before removing the old routing source.
LOCK TABLE public.project_environments IN ACCESS EXCLUSIVE MODE;
LOCK TABLE public.project_environment_gateways IN ACCESS EXCLUSIVE MODE;

CREATE TEMP TABLE routing_environments_to_sync ON COMMIT DROP AS
SELECT pe.id
FROM public.project_environments pe
LEFT JOIN (
    SELECT project_environment_id, array_agg(sms_gateway_id ORDER BY priority) AS saved_ids
    FROM public.project_environment_gateways
    GROUP BY project_environment_id
) peg ON peg.project_environment_id = pe.id
WHERE pe.gateway_ids IS DISTINCT FROM COALESCE(peg.saved_ids, '{}'::uuid[]);

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM routing_environments_to_sync sync
        JOIN public.project_environment_gateways peg ON peg.project_environment_id = sync.id
        WHERE NOT peg.is_enabled OR peg.modified_by IS NOT NULL OR peg.modified_at IS NOT NULL
    ) THEN
        RAISE EXCEPTION 'Gateway cutover halted: changed legacy routes also have modified mapping assignments';
    END IF;
END;
$$;

DELETE FROM public.project_environment_gateways peg
USING routing_environments_to_sync sync
WHERE peg.project_environment_id = sync.id;

-- Constraints reject duplicate or missing gateways and roll the whole migration back.
INSERT INTO public.project_environment_gateways (
    project_environment_id, sms_gateway_id, priority, created_by, created_at
)
SELECT pe.id, g.gateway_id, g.ord::int, pe.created_by, pe.created_at
FROM routing_environments_to_sync sync
JOIN public.project_environments pe ON pe.id = sync.id
CROSS JOIN LATERAL unnest(pe.gateway_ids) WITH ORDINALITY AS g(gateway_id, ord);

ALTER TABLE public.project_environments
    DROP CONSTRAINT ck_pe_gateway_ids,
    DROP COLUMN gateway_ids;
