-- created_by is the all-zero UUID: seeded by the system, not by a user.
INSERT INTO public.environments (env_code, description, created_by)
VALUES
    ('DEV',  'Development',             '00000000-0000-0000-0000-000000000000'),
    ('UAT',  'User Acceptance Testing', '00000000-0000-0000-0000-000000000000'),
    ('PROD', 'Production',              '00000000-0000-0000-0000-000000000000')
ON CONFLICT (env_code) DO NOTHING;
