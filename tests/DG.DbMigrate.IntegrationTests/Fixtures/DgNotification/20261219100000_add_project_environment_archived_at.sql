-- archived_at: the environment was removed from its project; its SMS history still points at the row.
ALTER TABLE public.project_environments
    ADD COLUMN archived_at TIMESTAMPTZ,
    ADD CONSTRAINT ck_pe_archived_disabled CHECK (archived_at IS NULL OR NOT is_enabled);
