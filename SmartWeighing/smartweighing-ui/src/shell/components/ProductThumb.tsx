/* ==========================================================================
   Growth Enzyme WeighPOS — Product Thumbnail
   Lightweight SVG product art for the catalogue grid.
   ========================================================================== */

import type { ReactNode } from 'react'
import type { Product } from './productTypes'

export interface ProductThumbProps {
  product: Product
  className?: string
}

interface ArtDef {
  bg: string
  svg: ReactNode
}

const ART: Record<string, ArtDef> = {
  tomato: {
    bg: '#FDE8E6',
    svg: (
      <>
        <ellipse cx="32" cy="36" rx="16" ry="14" fill="#E85D4C" />
        <ellipse cx="28" cy="32" rx="5" ry="3" fill="#F08A7C" opacity="0.7" />
        <path d="M32 22v6M28 24l4 4 4-4" stroke="#16A34A" strokeWidth="2.5" fill="none" strokeLinecap="round" />
      </>
    ),
  },
  onion: {
    bg: '#F3E8F0',
    svg: (
      <>
        <ellipse cx="32" cy="38" rx="14" ry="13" fill="#C4789A" />
        <path d="M32 18c2 6 2 10 0 14-2-4-2-8 0-14z" fill="#8B5A72" />
        <path d="M24 34c4 8 12 8 16 0" stroke="#A66582" strokeWidth="1.5" fill="none" />
      </>
    ),
  },
  apple: {
    bg: '#FDECE6',
    svg: (
      <>
        <path d="M32 24c6-4 16-2 16 10 0 10-6 20-16 20S16 44 16 34c0-12 10-14 16-10z" fill="#E85D4C" />
        <path d="M32 24v-6c4-2 8 0 8 4" stroke="#5C4033" strokeWidth="2" fill="none" strokeLinecap="round" />
      </>
    ),
  },
  banana: {
    bg: '#FFF6D6',
    svg: (
      <>
        <path d="M18 28c2 14 14 22 28 18-4 4-14 6-22 2S14 34 18 28z" fill="#F5C842" />
        <path d="M20 30c4 10 14 16 24 14" stroke="#E0A820" strokeWidth="2" fill="none" />
      </>
    ),
  },
  potato: {
    bg: '#F3EDE0',
    svg: (
      <>
        <ellipse cx="32" cy="36" rx="16" ry="12" fill="#C4A574" transform="rotate(-12 32 36)" />
        <circle cx="26" cy="34" r="1.5" fill="#8B7355" />
        <circle cx="34" cy="38" r="1.5" fill="#8B7355" />
        <circle cx="38" cy="32" r="1.5" fill="#8B7355" />
      </>
    ),
  },
  carrot: {
    bg: '#FFF0E0',
    svg: (
      <>
        <path d="M32 20l8 36-8-4-8 4 8-36z" fill="#F08A24" />
        <path d="M28 32h8M30 40h4" stroke="#D97010" strokeWidth="1.5" />
        <path d="M32 20v-6M28 16l4 4 4-4" stroke="#16A34A" strokeWidth="2.5" fill="none" strokeLinecap="round" />
      </>
    ),
  },
  spinach: {
    bg: '#E7F3EC',
    svg: (
      <>
        <path d="M32 48c-12-4-16-18-10-28 10 2 16 12 14 24" fill="#16A34A" />
        <path d="M32 48c12-4 16-18 10-28-10 2-16 12-14 24" fill="#4CAF75" />
        <path d="M32 48V22" stroke="#2F8452" strokeWidth="2" />
      </>
    ),
  },
  cucumber: {
    bg: '#E7F3EC',
    svg: <rect x="20" y="28" width="24" height="16" rx="8" fill="#5CB85C" transform="rotate(-25 32 36)" />,
  },
  milk: {
    bg: '#EEF4F8',
    svg: (
      <>
        <path d="M24 24h16v28H24z" fill="#F5F8FA" stroke="#B8C8D4" strokeWidth="1.5" />
        <path d="M24 24l4-6h8l4 6" fill="#E8EEF2" stroke="#B8C8D4" strokeWidth="1.5" />
        <rect x="26" y="34" width="12" height="10" rx="1" fill="#5B9BD5" opacity="0.35" />
      </>
    ),
  },
  curd: {
    bg: '#F5F8FA',
    svg: (
      <>
        <ellipse cx="32" cy="40" rx="14" ry="8" fill="#E8EEF2" />
        <path d="M18 40v-4c0-6 6-10 14-10s14 4 14 10v4" fill="#F5F8FA" stroke="#B8C8D4" strokeWidth="1.5" />
      </>
    ),
  },
  eggs: {
    bg: '#FFF8E8',
    svg: (
      <>
        <ellipse cx="26" cy="38" rx="8" ry="11" fill="#F5E6C8" stroke="#E0C89A" strokeWidth="1" />
        <ellipse cx="40" cy="36" rx="8" ry="11" fill="#F5E6C8" stroke="#E0C89A" strokeWidth="1" />
        <ellipse cx="33" cy="42" rx="7" ry="10" fill="#FFF5E0" stroke="#E0C89A" strokeWidth="1" />
      </>
    ),
  },
  paneer: {
    bg: '#F7F5F0',
    svg: (
      <>
        <rect x="20" y="28" width="24" height="20" rx="3" fill="#FFFDF5" stroke="#E0D8C8" strokeWidth="1.5" />
        <path d="M20 34h24M28 28v20M36 28v20" stroke="#E8E0D0" strokeWidth="1" />
      </>
    ),
  },
  butter: {
    bg: '#FFF6D6',
    svg: (
      <>
        <rect x="18" y="32" width="28" height="14" rx="2" fill="#F5C842" />
        <rect x="18" y="28" width="28" height="6" rx="2" fill="#F7D86A" />
        <path d="M22 38h20" stroke="#E0A820" strokeWidth="1.5" />
      </>
    ),
  },
  bread: {
    bg: '#F5EDE0',
    svg: (
      <>
        <path d="M18 36c0-8 6-12 14-12s14 4 14 12v10H18V36z" fill="#D4A574" />
        <path d="M18 38h28" stroke="#C49564" strokeWidth="1.5" />
      </>
    ),
  },
  croissant: {
    bg: '#FFF4E0',
    svg: (
      <>
        <path d="M16 40c4-12 14-18 24-14 4 2 8 6 8 12-8-2-16 0-22 6-4 2-8 2-10-4z" fill="#E8B86D" />
        <path d="M22 36c6-4 14-4 20 0" stroke="#D4A050" strokeWidth="1.5" fill="none" />
      </>
    ),
  },
  chicken: {
    bg: '#F8ECE8',
    svg: (
      <>
        <ellipse cx="32" cy="36" rx="14" ry="12" fill="#E8A090" />
        <path d="M22 32c4-6 12-8 18-4" stroke="#D48878" strokeWidth="2" fill="none" />
      </>
    ),
  },
  fish: {
    bg: '#E8F0F5',
    svg: (
      <>
        <path d="M16 36c6-10 20-12 28-4-6 10-20 12-28 4z" fill="#7BA3B8" />
        <path d="M44 32l8-6v16l-8-6" fill="#6A92A8" />
        <circle cx="24" cy="34" r="1.5" fill="#252525" />
      </>
    ),
  },
  rice: {
    bg: '#F5F2EA',
    svg: (
      <>
        <path d="M18 40c0-8 6-14 14-14s14 6 14 14H18z" fill="#E8E0D0" />
        <ellipse cx="32" cy="40" rx="14" ry="4" fill="#FFFDF5" stroke="#D4C8B0" strokeWidth="1" />
      </>
    ),
  },
  sugar: {
    bg: '#F5F5F2',
    svg: (
      <>
        <rect x="22" y="28" width="20" height="20" rx="2" fill="#FAFAF8" stroke="#D4D4D0" strokeWidth="1.5" />
        <path d="M22 36h20" stroke="#E0E0DC" strokeWidth="1" />
      </>
    ),
  },
  pasta: {
    bg: '#FFF6E0',
    svg: (
      <>
        <path d="M20 30c4 0 4 8 8 8s4-8 8-8 4 8 8 8" stroke="#F0C860" strokeWidth="3" fill="none" strokeLinecap="round" />
        <path d="M20 38c4 0 4 8 8 8s4-8 8-8 4 8 8 8" stroke="#E8B840" strokeWidth="3" fill="none" strokeLinecap="round" />
      </>
    ),
  },
  oil: {
    bg: '#FFF8E0',
    svg: (
      <>
        <path d="M26 22h12v4l2 4v20H24V30l2-4v-4z" fill="#F5D060" stroke="#D4A830" strokeWidth="1.5" />
        <rect x="28" y="18" width="8" height="4" rx="1" fill="#D4A830" />
      </>
    ),
  },
  tea: {
    bg: '#E8F0E8',
    svg: (
      <>
        <path d="M22 30h16c0 10-4 16-8 16s-8-6-8-16z" fill="#5C8A5C" />
        <path d="M38 34c4 0 6 2 6 5s-2 5-6 5" stroke="#5C8A5C" strokeWidth="2" fill="none" />
        <ellipse cx="30" cy="30" rx="8" ry="3" fill="#4A7A4A" />
      </>
    ),
  },
  coffee: {
    bg: '#F0E8E0',
    svg: (
      <>
        <ellipse cx="32" cy="40" rx="12" ry="6" fill="#5C4033" />
        <ellipse cx="32" cy="38" rx="12" ry="6" fill="#6B4C3A" />
        <ellipse cx="32" cy="38" rx="8" ry="4" fill="#4A3020" />
      </>
    ),
  },
  juice: {
    bg: '#FFF0E0',
    svg: (
      <>
        <path d="M24 22h16l-2 28H26l-2-28z" fill="#FFB84D" opacity="0.9" />
        <path d="M24 22h16" stroke="#E89020" strokeWidth="2" />
        <rect x="30" y="16" width="4" height="8" rx="1" fill="#16A34A" transform="rotate(15 32 20)" />
      </>
    ),
  },
  soda: {
    bg: '#E8F0F5',
    svg: (
      <>
        <rect x="24" y="22" width="16" height="30" rx="3" fill="#5B9BD5" />
        <rect x="24" y="22" width="16" height="8" rx="3" fill="#4A8AC4" />
        <ellipse cx="32" cy="22" rx="8" ry="2" fill="#6AABDE" />
      </>
    ),
  },
}

const CATEGORY_FALLBACK: Record<string, ArtDef> = {
  Produce: { bg: '#ECFDF5', svg: <path d="M32 48c-12-4-16-18-10-28 10 2 16 12 14 24" fill="#16A34A" /> },
  Dairy: { bg: '#EEF4F8', svg: <rect x="26" y="24" width="12" height="24" rx="2" fill="#B8C8D4" /> },
  Bakery: { bg: '#F5EDE0', svg: <path d="M20 40c0-10 6-16 12-16s12 6 12 16H20z" fill="#D4A574" /> },
  Meat: { bg: '#F8ECE8', svg: <ellipse cx="32" cy="36" rx="14" ry="12" fill="#E8A090" /> },
  Beverages: { bg: '#FFF0E0', svg: <rect x="26" y="22" width="12" height="28" rx="2" fill="#FFB84D" /> },
  Pantry: { bg: '#F5F2EA', svg: <rect x="22" y="26" width="20" height="22" rx="2" fill="#D4C8B0" /> },
}

const KEYWORDS: Array<[RegExp, string]> = [
  [/tomato/i, 'tomato'],
  [/onion/i, 'onion'],
  [/apple/i, 'apple'],
  [/banana/i, 'banana'],
  [/potato/i, 'potato'],
  [/carrot/i, 'carrot'],
  [/spinach|greens/i, 'spinach'],
  [/cucumber/i, 'cucumber'],
  [/milk/i, 'milk'],
  [/curd|yogurt/i, 'curd'],
  [/egg/i, 'eggs'],
  [/paneer/i, 'paneer'],
  [/butter/i, 'butter'],
  [/bread/i, 'bread'],
  [/croissant/i, 'croissant'],
  [/chicken/i, 'chicken'],
  [/fish|rohu/i, 'fish'],
  [/rice/i, 'rice'],
  [/sugar/i, 'sugar'],
  [/pasta/i, 'pasta'],
  [/oil/i, 'oil'],
  [/tea/i, 'tea'],
  [/coffee/i, 'coffee'],
  [/juice/i, 'juice'],
  [/soda/i, 'soda'],
]

const resolveArt = (product: Product): ArtDef => {
  for (const [pattern, key] of KEYWORDS) {
    if (pattern.test(product.name)) return ART[key]
  }
  return (
    CATEGORY_FALLBACK[product.category] ?? {
      bg: '#F5F5F5',
      svg: (
        <text x="32" y="38" textAnchor="middle" fontSize="18" fontWeight="600" fill="#777777">
          {product.name.charAt(0).toUpperCase()}
        </text>
      ),
    }
  )
}

const ProductThumb = ({ product, className }: ProductThumbProps) => {
  const art = resolveArt(product)
  return (
    <div
      className={['product-thumb', className ?? ''].filter(Boolean).join(' ')}
      style={{ background: art.bg }}
      aria-hidden
    >
      <svg
        className="product-thumb__svg"
        viewBox="0 0 64 64"
        width="72"
        height="72"
        xmlns="http://www.w3.org/2000/svg"
      >
        {art.svg}
      </svg>
    </div>
  )
}

ProductThumb.displayName = 'ProductThumb'
export default ProductThumb
