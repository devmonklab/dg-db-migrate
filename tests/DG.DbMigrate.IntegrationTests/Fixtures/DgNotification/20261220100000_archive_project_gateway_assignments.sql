-- Preserve archived-project routing history without treating it as a live assignment.
ALTER TABLE public.project_environment_gateways
    ADD COLUMN archived_at TIMESTAMPTZ,
    ADD CONSTRAINT ck_peg_archived_disabled CHECK (archived_at IS NULL OR NOT is_enabled);

-- Retained mappings may exist for already archived projects; deleted mappings cannot be recovered.
UPDATE public.project_environments pe
SET is_enabled = FALSE, archived_at = p.archived_at,
    modified_by = p.archived_by, modified_at = p.archived_at
FROM public.projects p
WHERE pe.project_id = p.id AND NOT p.is_active
  AND p.archived_at IS NOT NULL AND pe.archived_at IS NULL;

UPDATE public.project_environment_gateways peg
SET is_enabled = FALSE, archived_at = p.archived_at,
    modified_by = p.archived_by, modified_at = p.archived_at
FROM public.project_environments pe
JOIN public.projects p ON p.id = pe.project_id
WHERE peg.project_environment_id = pe.id AND NOT p.is_active AND p.archived_at IS NOT NULL;
