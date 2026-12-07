/* ==========================================================================
   Growth Enzyme WeighPOS — Mock Supplier Data
   Supplier ids match the supplierMapping ids used by the product catalogue.
   ========================================================================== */

import type { Supplier } from '../types'

export const MOCK_SUPPLIERS: Supplier[] = [
  {
    id: 's001',
    name: 'Green Valley Farms',
    code: 'GVF',
    gstin: '33AABCG1234F1Z5',
    phone: '+91 98430 11223',
    city: 'Erode',
  },
  {
    id: 's002',
    name: 'Hillside Orchards',
    code: 'HSO',
    gstin: '33AABCH5678G1Z2',
    phone: '+91 98431 44556',
    city: 'Coimbatore',
  },
  {
    id: 's003',
    name: 'Royal Grains',
    code: 'RGR',
    gstin: '33AABCR9012H1Z8',
    phone: '+91 98432 77889',
    city: 'Trichy',
  },
  {
    id: 's004',
    name: 'Coastal Nuts',
    code: 'CNT',
    gstin: '33AABCN3456J1Z1',
    phone: '+91 98433 22334',
    city: 'Madurai',
  },
  {
    id: 's005',
    name: 'Green Dairy',
    code: 'GDR',
    gstin: '33AABCD7890K1Z4',
    phone: '+91 98434 55667',
    city: 'Salem',
  },
  {
    id: 's006',
    name: 'Sunrise Distributors',
    code: 'SND',
    gstin: '33AABCS2345L1Z7',
    phone: '+91 98435 88990',
    city: 'Chennai',
  },
]
