-- Prepare normalized gateway assignments without changing existing routing readers/writers.
-- Keep gateway_ids authoritative until cutover; reconcile any writes after this backfill.
LOCK TABLE public.project_environments IN SHARE ROW EXCLUSIVE MODE;

CREATE TABLE public.project_environment_gateways (
    project_environment_id UUID NOT NULL,
    sms_gateway_id UUID NOT NULL,
    priority INTEGER NOT NULL,
    is_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID,
    modified_at TIMESTAMPTZ,
    CONSTRAINT pk_project_environment_gateways PRIMARY KEY (project_environment_id, sms_gateway_id),
    CONSTRAINT fk_peg_project_environment FOREIGN KEY (project_environment_id)
        REFERENCES public.project_environments(id),
    CONSTRAINT fk_peg_sms_gateway FOREIGN KEY (sms_gateway_id)
        REFERENCES public.sms_gateways(id),
    CONSTRAINT uq_peg_priority UNIQUE (project_environment_id, priority) DEFERRABLE INITIALLY IMMEDIATE,
    CONSTRAINT ck_peg_priority CHECK (priority > 0)
);

CREATE INDEX ix_peg_sms_gateway_id ON public.project_environment_gateways (sms_gateway_id);

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM public.project_environments pe
        CROSS JOIN LATERAL unnest(pe.gateway_ids) AS g(gateway_id)
        GROUP BY pe.id, g.gateway_id
        HAVING count(*) > 1
    ) THEN
        RAISE EXCEPTION 'Cannot backfill project_environment_gateways: duplicate gateway_ids within a project environment';
    END IF;

    IF EXISTS (
        SELECT 1
        FROM public.project_environments pe
        CROSS JOIN LATERAL unnest(pe.gateway_ids) AS g(gateway_id)
        LEFT JOIN public.sms_gateways sg ON sg.id = g.gateway_id
        WHERE sg.id IS NULL
    ) THEN
        RAISE EXCEPTION 'Cannot backfill project_environment_gateways: gateway_ids references a missing SMS gateway';
    END IF;
END;
$$;

-- The legacy array has no assignment switch or assignment audit history.
-- Use the environment's creation metadata as migration provenance, not as historical assignment events.
INSERT INTO public.project_environment_gateways (
    project_environment_id, sms_gateway_id, priority, created_by, created_at
)
SELECT pe.id, g.gateway_id, g.ord::integer, pe.created_by, pe.created_at
FROM public.project_environments pe
CROSS JOIN LATERAL unnest(pe.gateway_ids) WITH ORDINALITY AS g(gateway_id, ord);

DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM public.project_environments pe
        LEFT JOIN (
            SELECT project_environment_id, array_agg(sms_gateway_id ORDER BY priority) AS gateway_ids
            FROM public.project_environment_gateways
            GROUP BY project_environment_id
        ) peg ON peg.project_environment_id = pe.id
        WHERE pe.gateway_ids IS DISTINCT FROM COALESCE(peg.gateway_ids, '{}'::uuid[])
    ) THEN
        RAISE EXCEPTION 'project_environment_gateways backfill does not match the saved gateway order';
    END IF;
END;
$$;
