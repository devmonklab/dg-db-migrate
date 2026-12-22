CREATE TABLE public.projects (
    id UUID NOT NULL DEFAULT gen_random_uuid(),
    name VARCHAR(150) NOT NULL,
    icon_object_key TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    archived_at TIMESTAMPTZ,
    archived_by UUID,
    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID,
    modified_at TIMESTAMPTZ,
    PRIMARY KEY (id),
    CONSTRAINT ck_projects_name CHECK (btrim(name) <> ''),
    CONSTRAINT ck_projects_archive CHECK (archived_at IS NULL OR NOT is_active)
);

CREATE UNIQUE INDEX ux_projects_live_name
    ON public.projects (lower(btrim(name)))
    WHERE archived_at IS NULL;
