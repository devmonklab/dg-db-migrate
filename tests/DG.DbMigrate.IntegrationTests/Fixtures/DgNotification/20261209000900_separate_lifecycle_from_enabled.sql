-- is_active means the gateway or project is not archived; is_enabled is its switch.
ALTER TABLE public.sms_gateways ADD COLUMN is_enabled BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE public.projects ADD COLUMN is_enabled BOOLEAN NOT NULL DEFAULT TRUE;

-- RHS values are from the existing row, preserving previously switched-off local records.
UPDATE public.sms_gateways
SET is_enabled = is_active AND archived_at IS NULL,
    is_active = archived_at IS NULL;

UPDATE public.projects
SET is_enabled = is_active AND archived_at IS NULL,
    is_active = archived_at IS NULL;

ALTER TABLE public.sms_gateways
    DROP CONSTRAINT ck_sg_archive,
    ADD CONSTRAINT ck_sg_enabled_requires_active CHECK (is_active OR NOT is_enabled);
ALTER TABLE public.projects
    DROP CONSTRAINT ck_projects_archive,
    ADD CONSTRAINT ck_projects_enabled_requires_active CHECK (is_active OR NOT is_enabled);

DROP INDEX public.ux_projects_live_name;
CREATE UNIQUE INDEX ux_projects_live_name
    ON public.projects (lower(btrim(name)))
    WHERE is_active;

-- Environments already had one switch and no separate archive state.
ALTER TABLE public.project_environments RENAME COLUMN is_active TO is_enabled;
