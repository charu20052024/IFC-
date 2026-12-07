import '../components.css'

export interface BadgeProps {
  variant?: 'primary' | 'secondary' | 'neutral' | 'danger'
  children: React.ReactNode
  className?: string
}

const Badge = ({ variant = 'neutral', children, className = '' }: BadgeProps) => {
  return (
    <span className={`badge badge-${variant} ${className}`}>{children}</span>
  )
}

Badge.displayName = 'Badge'
export default Badge
