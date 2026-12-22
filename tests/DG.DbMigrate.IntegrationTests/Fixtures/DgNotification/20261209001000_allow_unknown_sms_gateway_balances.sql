ALTER TABLE public.sms_gateways
    ALTER COLUMN masking_available_balance DROP NOT NULL,
    ALTER COLUMN masking_available_balance DROP DEFAULT,
    ALTER COLUMN non_masking_available_balance DROP NOT NULL,
    ALTER COLUMN non_masking_available_balance DROP DEFAULT;

-- The old default was 0, with no way to tell default values from recorded zeroes.
UPDATE public.sms_gateways
SET masking_available_balance = NULLIF(masking_available_balance, 0),
    non_masking_available_balance = NULLIF(non_masking_available_balance, 0)
WHERE masking_available_balance = 0 OR non_masking_available_balance = 0;
