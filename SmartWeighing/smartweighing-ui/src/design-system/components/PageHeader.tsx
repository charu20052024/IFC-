import '../components.css'

export interface PageHeaderProps {
  title: string
  subtitle?: string
  actions?: React.ReactNode
  className?: string
}

const PageHeader = ({
  title,
  subtitle,
  actions,
  className = '',
}: PageHeaderProps) => {
  return (
    <header className={`page-header ${className}`}>
      <div>
        <h1 className="page-header-title">{title}</h1>
        {subtitle && <p className="page-header-subtitle">{subtitle}</p>}
      </div>
      {actions && <div className="page-header-actions">{actions}</div>}
    </header>
  )
}

PageHeader.displayName = 'PageHeader'
export default PageHeader
