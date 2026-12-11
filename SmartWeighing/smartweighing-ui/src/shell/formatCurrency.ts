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
  const digits = `${wholeText}${fractionText}`
  const decimalPlaces = fractionText.length - exponent

  let paiseDigits: string
  if (decimalPlaces <= 0) {
    paiseDigits = `${digits}${'0'.repeat(2 - decimalPlaces)}`
  } else if (decimalPlaces <= 2) {
    paiseDigits = `${digits}${'0'.repeat(2 - decimalPlaces)}`
  } else {
    const keepLength = digits.length - (decimalPlaces - 2)
    paiseDigits = keepLength > 0 ? digits.slice(0, keepLength) : '0'
    const discarded = keepLength > 0
      ? digits.slice(keepLength)
      : digits
    if (discarded.length > 0 && Number(discarded[0]) >= 5) {
      paiseDigits = (BigInt(paiseDigits) + 1n).toString()
    }
  }

  const paise = BigInt(paiseDigits)
  return paise <= BigInt(Number.MAX_SAFE_INTEGER) ? Number(paise) : 0
}
