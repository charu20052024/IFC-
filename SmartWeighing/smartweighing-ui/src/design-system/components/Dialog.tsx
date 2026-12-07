import { useEffect, useCallback } from 'react'
import '../components.css'

export interface DialogProps {
  open: boolean
  onClose: () => void
  title?: string
  description?: string
  children: React.ReactNode
  cancelLabel?: string
  confirmLabel?: string
  onConfirm?: () => void
  confirmVariant?: 'primary' | 'danger' | 'ghost'
  className?: string
}

const Dialog = ({
  open,
  onClose,
  title,
  description,
  children,
  cancelLabel = 'Cancel',
  confirmLabel,
  onConfirm,
  confirmVariant = 'primary',
  className = '',
}: DialogProps) => {
  const handleKeyDown = useCallback(
    (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose()
    },
    [onClose]
  )

  useEffect(() => {
    document.addEventListener('keydown', handleKeyDown)
    return () => document.removeEventListener('keydown', handleKeyDown)
  }, [handleKeyDown])

  if (!open) return null

  return (
    <div className="overlay" onClick={onClose}>
      <div
        className={`dialog ${className}`}
        onClick={(e) => e.stopPropagation()}
      >
        {title || description ? (
          <div className="dialog-header">
            <div>
              {title && <h2 className="dialog-title">{title}</h2>}
              {description && (
                <p className="dialog-description">{description}</p>
              )}
            </div>
            <button
              className="dialog-close"
              aria-label="Close dialog"
              onClick={onClose}
            >
              <svg
                xmlns="http://www.w3.org/2000/svg"
                width="16"
                height="16"
                viewBox="0 0 16 16"
                fill="none"
                stroke="currentColor"
                strokeWidth="1.5"
                strokeLinecap="round"
                strokeLinejoin="round"
              >
                <path d="M2 2l12 12M12 2l-12 12" />
              </svg>
            </button>
          </div>
        ) : null}
        <div className="dialog-content">{children}</div>
        {(confirmLabel || cancelLabel) && (
          <div className="dialog-footer">
            {cancelLabel && (
              <button
                type="button"
                className="btn btn-ghost btn-md"
                onClick={onClose}
              >
                {cancelLabel}
              </button>
            )}
            {confirmLabel && onConfirm && (
              <button
                type="button"
                className={`btn btn-${confirmVariant} btn-md`}
                onClick={onConfirm}
              >
                {confirmLabel}
              </button>
            )}
          </div>
        )}
      </div>
    </div>
  )
}

Dialog.displayName = 'Dialog'
export default Dialog
