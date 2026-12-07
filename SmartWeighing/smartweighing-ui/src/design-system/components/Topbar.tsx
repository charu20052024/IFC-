import '../components.css'

export interface TopbarProps {
  brand?: React.ReactNode
  actions?: React.ReactNode
  className?: string
}

const Topbar = ({
  brand,
  actions,
  className = '',
}: TopbarProps) => {
  return (
    <div className={`topbar ${className}`}>
      {brand && <div className="topbar-brand">{brand}</div>}
      {actions && <div className="topbar-actions">{actions}</div>}
    </div>
  )
}

Topbar.displayName = 'Topbar'
export default Topbar
