CREATE TABLE products (
    product_id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    name text NOT NULL,
    price numeric(12, 2) NOT NULL,
    available boolean NOT NULL DEFAULT true,
    timestamp timestamptz NOT NULL DEFAULT now()
);
COMMENT ON TABLE products IS 'Products available for purchase';
CREATE FUNCTION product_count() RETURNS bigint LANGUAGE sql AS
    'SELECT count(*) FROM public.products';
