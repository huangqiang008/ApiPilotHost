const assert = require('node:assert/strict')

// Exercise the rendered workbench with long display values, without changing fixture records.
module.exports = async function checkLayout(page, section) {
  const original = page.viewportSize()
  const failures = []
  try {
    for (const width of [1440, 1081, 900, 640, 390, 320]) {
      await page.setViewportSize({ width, height: 900 })
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve()))))
      const issues = await page.evaluate(section => {
        const main = document.querySelector('#main')
        const issues = []
        const check = (ok, message) => { if (!ok) issues.push(message) }
        const get = selector => {
          const el = document.querySelector(selector)
          if (!el) throw Error('Missing layout fixture: ' + selector)
          return el
        }
        function stress(selector, text, verify) {
          const el = get(selector)
          const node = Array.from(el.childNodes).find(n => n.nodeType === Node.TEXT_NODE && n.textContent.trim())
          const original = node.data
          try { node.data = text; verify(el) } finally { node.data = original }
        }
        const fits = el => el.scrollWidth <= el.clientWidth + 1
        const singleLine = el => el.getBoundingClientRect().height < 2 * parseFloat(getComputedStyle(el).fontSize)
        const long = 'ProductPreviewDomain'.repeat(5)
        check(fits(main) && fits(get('.topbar')), 'page overflow')
        if (section === 'overview') {
          stress('main .metric-grid button .el-statistic__number', '12,345', el => {
            const icon = el.closest('button').querySelector('.metric-symbol').getBoundingClientRect()
            const number = el.getBoundingClientRect()
            check(singleLine(el), 'count split')
            check(!icon.width || number.right <= icon.left || number.top >= icon.bottom, 'count overlaps icon')
          })
        } else if (section === 'generation') {
          check(singleLine(get('#main .section-head h1')), 'generation title split')
        } else if (section === 'plan') {
          check(singleLine(get('.group-editor .section-head h2')), 'group heading split')
          stress('.parameter-field .el-form-item__label', long, el => {
            check(fits(el) && fits(main), 'parameter label overflow')
          })
        } else if (section === 'progress') {
          const box = get('#execution-progress').getBoundingClientRect()
          check(box.left >= 0 && box.right <= innerWidth, 'progress outside viewport')
        } else if (section === 'group') {
          const field = get('[data-group="d2"] .group-field')
          check(fits(field) && field.querySelector('input').clientWidth >= 80, 'group input squeezed')
        } else if (section === 'groupReport') {
          stress('.report-groups button:nth-child(2) > span', long, el => {
            check(fits(el.closest('button')) && fits(main), 'long group name clipped')
          })
        } else if (section === 'batch') {
          stress('.batch-category-select .el-checkbox__label', long, el => {
            check(fits(el.closest('.batch-category-select')), 'long category clipped')
          })
          stress('.batch-plan [data-open-plan] > span', long, el => {
            check(fits(el.closest('.batch-plan')) && fits(el.closest('button')), 'long plan clipped')
          })
        } else if (section === 'report') {
          const counts = get('.summary-counts')
          const copy = counts.cloneNode(true)
          counts.after(copy)
          try {
            for (const item of copy.children) item.textContent = '1234 步通过'
            check(fits(copy) && [...copy.children].every(singleLine), 'step count split')
          } finally { copy.remove() }
        }
        return issues
      }, section)
      failures.push(...issues.map(issue => section + ' ' + width + 'px: ' + issue))
    }
  } finally {
    await page.setViewportSize(original)
  }
  assert.deepEqual(failures, [])
}
