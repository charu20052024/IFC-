import '../components.css'

export interface ContentContainerProps {
  children: React.ReactNode
  narrow?: boolean
  className?: string
}

const ContentContainer = ({
  children,
  narrow = false,
  className = '',
}: ContentContainerProps) => {
  return (
    <div
      className={`content-container ${narrow ? 'narrow' : ''} ${className}`}
    >
      {children}
    </div>
  )
}

ContentContainer.displayName = 'ContentContainer'
export default ContentContainer
