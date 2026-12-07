import { forwardRef, type InputHTMLAttributes } from 'react'
import '../components.css'

export interface InputProps
  extends InputHTMLAttributes<HTMLInputElement> {
  error?: boolean
  label?: string
}

const Input = forwardRef<HTMLInputElement, InputProps>(
  ({ error = false, label, className = '', id, ...props }, ref) => {
    const inputId = id || `input-${Math.random().toString(36).slice(2)}`
    return (
      <div className="input-wrapper">
        {label && (
          <label htmlFor={inputId} className="input-label">
            {label}
          </label>
        )}
        <input
          ref={ref}
          id={inputId}
          className={`input ${error ? 'input-error' : ''} ${className}`}
          {...props}
        />
      </div>
    )
  }
)

Input.displayName = 'Input'
export default Input
