CREATE TABLE public.project_environments (
    id UUID NOT NULL DEFAULT gen_random_uuid(),
    name VARCHAR(150) NOT NULL,
    project_id UUID NOT NULL,
    environment_id UUID NOT NULL,
    client_id VARCHAR(100) NOT NULL,
    client_secret VARCHAR(100) NOT NULL,
    gateway_ids UUID[] NOT NULL DEFAULT '{}',
    routing_version BIGINT NOT NULL DEFAULT 1,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID,
    modified_at TIMESTAMPTZ,
    PRIMARY KEY (id),
    UNIQUE (client_id),
    UNIQUE (client_secret),
    CONSTRAINT fk_pe_project FOREIGN KEY (project_id) REFERENCES public.projects(id),
    CONSTRAINT fk_pe_environment FOREIGN KEY (environment_id) REFERENCES public.environments(id),
    CONSTRAINT uq_pe_project_environment UNIQUE (project_id, environment_id),
    CONSTRAINT ck_pe_routing_version CHECK (routing_version > 0),
    CONSTRAINT ck_pe_gateway_ids CHECK (CASE WHEN cardinality(gateway_ids) = 0 THEN TRUE WHEN array_ndims(gateway_ids) = 1 AND array_lower(gateway_ids, 1) = 1 THEN array_position(gateway_ids, NULL::UUID) IS NULL ELSE FALSE END)
);

