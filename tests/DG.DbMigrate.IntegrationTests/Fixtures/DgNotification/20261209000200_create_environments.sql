CREATE TABLE public.environments (
    id UUID NOT NULL DEFAULT gen_random_uuid(),
    env_code VARCHAR(20) NOT NULL,
    description VARCHAR(150),
    created_by UUID NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    modified_by UUID,
    modified_at TIMESTAMPTZ,
    PRIMARY KEY (id),
    UNIQUE (env_code)
);

