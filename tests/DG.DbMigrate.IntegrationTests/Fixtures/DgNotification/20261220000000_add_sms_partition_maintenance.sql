-- Creates any missing monthly partitions (Asia/Dhaka business month). Run daily by the API's Hangfire job.
-- lock_timeout: give up rather than queue log writes behind a long query; the next run retries.
CREATE OR REPLACE FUNCTION public.ensure_sms_partitions(months_ahead INTEGER DEFAULT 3)
RETURNS void LANGUAGE plpgsql SET lock_timeout = '5s' AS $$
DECLARE
    month_start DATE;
    parent TEXT;
BEGIN
    FOR i IN 0..months_ahead LOOP
        month_start := (date_trunc('month', now() AT TIME ZONE 'Asia/Dhaka') + make_interval(months => i))::date;
        FOREACH parent IN ARRAY ARRAY['sms_requests','sms_audit_logs'] LOOP
            EXECUTE format('CREATE TABLE IF NOT EXISTS public.%I PARTITION OF public.%I FOR VALUES FROM (%L) TO (%L)',
                parent || '_' || to_char(month_start, 'YYYY_MM'), parent,
                month_start::timestamp AT TIME ZONE 'Asia/Dhaka',
                (month_start + interval '1 month')::timestamp AT TIME ZONE 'Asia/Dhaka');
        END LOOP;
    END LOOP;
END $$;

SELECT public.ensure_sms_partitions();
