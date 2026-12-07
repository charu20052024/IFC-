import '../components.css'

export interface SidebarProps {
  children: React.ReactNode
  className?: string
}

const Sidebar = ({ children, className = '' }: SidebarProps) => {
  return (
    <aside className={`sidebar ${className}`}>{children}</aside>
  )
}

Sidebar.displayName = 'Sidebar'
export default Sidebar

export interface SidebarItemProps {
  href?: string
  onClick?: () => void
  active?: boolean
  icon?: React.ReactNode
  children: React.ReactNode
  className?: string
}

export const SidebarItem = ({
  href,
  onClick,
  active = false,
  icon,
  children,
  className = '',
}: SidebarItemProps) => {
  const handleClick = (e: React.MouseEvent) => {
    if (href) return
    onClick?.()
    e.preventDefault()
  }

  return (
    <a
      href={href}
      onClick={handleClick}
      className={`sidebar-item ${active ? 'active' : ''} ${className}`}
      aria-current={active ? 'page' : undefined}
    >
      {icon && <span className="sidebar-item-icon">{icon}</span>}
      {children}
    </a>
  )
}

export interface SidebarSectionProps {
  label: string
  children: React.ReactNode
}

export const SidebarSection = ({
  label,
  children,
}: SidebarSectionProps) => {
  return (
    <div className="sidebar-section">
      <span className="sidebar-section-label">{label}</span>
      {children}
    </div>
  )
}
