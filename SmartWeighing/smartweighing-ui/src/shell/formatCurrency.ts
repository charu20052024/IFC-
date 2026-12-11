const inrFormatter = new Intl.NumberFormat('en-IN', {
  style: 'currency',
  currency: 'INR',
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
})

export const formatCurrency = (amount: number) => inrFormatter.format(amount)

export function rupeesToPaise(rupees: number): number {
  if (!Number.isFinite(rupees) || rupees < 0) return 0
  const raw = rupees.toString().toLowerCase()
  let coefficient: string
  let exponent = 0

  if (raw.includes('e')) {
    const parts = raw.split('e')
    coefficient = parts[0]
    exponent = Number(parts[1])
  } else {
    coefficient = raw
  }

  const [wholeText, fractionText = ''] = coefficient.split('.')
  const digits = `${wholeText}${fractionText}`.replace(/^0+(?=\d)/, '')
  const decimalPoint = wholeText.length + exponent
  const expanded =
    decimalPoint <= 0
      ? `0.${'0'.repeat(-decimalPoint)}${digits}`
      : decimalPoint >= digits.length
        ? `${digits}${'0'.repeat(decimalPoint - digits.length)}`
        : `${digits.slice(0, decimalPoint)}.${digits.slice(decimalPoint)}`

  const [expandedWhole = '0', expandedFraction = ''] = expanded.split('.')
  const hundredths = (expandedFraction + '00').slice(0, 2)
  let paise = BigInt(expandedWhole || '0') * 100n +
    BigInt(hundredths.padStart(2, '0'))
  if (expandedFraction.length > 2 && Number(expandedFraction[2]) >= 5) {
    paise += 1n
  }

  return paise <= BigInt(Number.MAX_SAFE_INTEGER) ? Number(paise) : 0
}
