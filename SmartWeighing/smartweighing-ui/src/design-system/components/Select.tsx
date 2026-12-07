import { forwardRef, type SelectHTMLAttributes } from 'react'
import '../components.css'

export interface SelectProps
  extends SelectHTMLAttributes<HTMLSelectElement> {
  label?: string
}

const Select = forwardRef<HTMLSelectElement, SelectProps>(
  ({ label, className = '', id, ...props }, ref) => {
    const selectId = id || `select-${Math.random().toString(36).slice(2)}`
    return (
      <div className="select-wrapper">
        {label && (
          <label htmlFor={selectId} className="input-label">
            {label}
          </label>
        )}
        <select
          ref={ref}
          id={selectId}
          className={`select ${className}`}
          {...props}
        />
      </div>
    )
  }
)

Select.displayName = 'Select'
export default Select
