const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const test = require('node:test');
const babel = require('@babel/core');

const root = path.resolve(__dirname, '../src');
function load(file, dependencies = {}) {
  const source = fs.readFileSync(path.join(root, file), 'utf8');
  const { code } = babel.transformSync(source, {
    configFile: false,
    babelrc: false,
    plugins: ['@babel/plugin-transform-modules-commonjs']
  });
  const exports = {};
  vm.runInNewContext(code, {
    exports,
    require: (id) => Object.hasOwn(dependencies, id) ? dependencies[id] : require(id)
  });
  return exports.default;
}
function initializer(file, name) {
  const source = fs.readFileSync(path.join(root, file), 'utf8');
  const ast = babel.parseSync(source, { configFile: false, babelrc: false });
  if (name === 'default') {
    return { source, node: ast.program.body.find((n) => n.type === 'ExportDefaultDeclaration').declaration };
  }
  for (const statement of ast.program.body) {
    const declaration = statement.declaration || statement;
    if (declaration.type !== 'VariableDeclaration') continue;
    const item = declaration.declarations.find((n) => n.id.name === name);
    if (item) return { source, node: item.init };
  }
  throw new Error(`Missing ${name}`);
}
function property(node, name) {
  return node.properties.find((p) => (p.key.name || p.key.value) === name).value;
}
const getNewAuthor = load('Utilities/Author/getNewAuthor.js');
const getNewBook = load('Utilities/Book/getNewBook.js', {
  'Utilities/Author/getNewAuthor': getNewAuthor
});

test('fresh search dialogs default both monitoring controls to none', () => {
  const { node } = initializer('Store/Actions/searchActions.js', 'defaultState');
  for (const name of ['authorDefaults', 'bookDefaults']) {
    const defaults = property(node, name);
    assert.equal(property(defaults, 'monitor').value, 'none');
    assert.equal(property(defaults, 'monitorNewItems').value, 'none');
  }
});
test('new root folder schema defaults both controls to none', () => {
  const { node } = initializer('Store/Actions/Settings/rootFolders.js', 'default');
  const schema = property(property(node, 'defaultState'), 'schema');
  assert.equal(property(schema, 'defaultMonitorOption').value, 'none');
  assert.equal(property(schema, 'defaultNewItemMonitorOption').value, 'none');
});
test('adding a book with missing/default options does not force monitoring', () => {
  for (const payload of [{}, { monitor: 'none', monitorNewItems: 'none' }]) {
    const book = getNewBook({ author: {}, foreignBookId: 'example' }, payload);
    assert.equal(book.monitored, false);
    assert.equal(book.author.addOptions.monitor, 'none');
    assert.equal(book.author.monitorNewItems, 'none');
    assert.equal(book.addOptions.searchForNewBook, false);
  }
});
test('adding an unmonitored book to an existing author does not change that author', () => {
  const author = { id: 7, monitorNewItems: 'all' };
  const book = getNewBook({ author }, { monitor: 'none' });
  assert.equal(book.monitored, false);
  assert.equal(author.monitorNewItems, 'all');
});
test('explicit all/specific-book monitoring and search choices are preserved', () => {
  for (const monitor of ['all', 'specificBook']) {
    const book = getNewBook({ author: {}, foreignBookId: 'example' }, {
      monitor, monitorNewItems: 'all', searchForNewBook: true
    });
    assert.equal(book.monitored, true);
    assert.equal(book.author.monitorNewItems, 'all');
    assert.equal(book.addOptions.searchForNewBook, true);
    if (monitor === 'specificBook') {
      assert.equal(book.author.addOptions.booksToMonitor[0], 'example');
    }
  }
});
